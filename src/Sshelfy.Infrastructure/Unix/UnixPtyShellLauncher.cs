using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Sshelfy.Core.Ssh;
using Sshelfy.Core.Terminal;
using Sshelfy.Infrastructure.Terminal;

namespace Sshelfy.Infrastructure.Unix;

/// <summary>
/// Local shells on Linux and macOS behind a pseudo terminal. The shell is started with posix_spawn (no managed code
/// runs between fork and exec) in a new session whose controlling terminal is the pty's slave side.
/// </summary>
public sealed class UnixPtyShellLauncher : ILocalShellLauncher
{
    public bool IsSupported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public Task<IReadOnlyList<LocalShellProfile>> DetectAsync(CancellationToken cancellationToken = default)
    {
        var shells = new List<LocalShellProfile>();
        if (!IsSupported)
            return Task.FromResult<IReadOnlyList<LocalShellProfile>>(shells);

        // A login shell on macOS (what Terminal.app does), an interactive one on Linux.
        var arguments = OperatingSystem.IsMacOS() ? "-l" : null;
        var candidates = new List<string>();
        if (Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } preferred)
            candidates.Add(preferred);
        candidates.AddRange(ReadEtcShells());
        candidates.AddRange(["/bin/bash", "/bin/zsh", "/usr/bin/fish", "/bin/sh"]);

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in candidates)
        {
            var name = Path.GetFileName(path);
            if (name.Length == 0 || !File.Exists(path) || !seenNames.Add(name))
                continue;
            shells.Add(new LocalShellProfile("unix:" + name, name, path, arguments));
        }

        return Task.FromResult<IReadOnlyList<LocalShellProfile>>(shells);
    }

    public Task<IShellChannel> StartAsync(LocalShellProfile profile, int columns, int rows, string? workingDirectory = null, CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
            throw new LocalShellException("Local terminals are not supported on this system.");
        return Task.Run<IShellChannel>(() => PtySession.Start(profile, columns, rows, workingDirectory), cancellationToken);
    }

    public string? FindOpenSsh()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, "ssh");
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static IEnumerable<string> ReadEtcShells()
    {
        try
        {
            return File.ReadAllLines("/etc/shells")
                .Select(l => l.Trim())
                .Where(l => l.StartsWith('/') && !l.EndsWith("/nologin", StringComparison.Ordinal) && !l.EndsWith("/false", StringComparison.Ordinal))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Splits "-l -c 'echo hi'" like a shell would (quotes, no expansion).</summary>
    internal static List<string> SplitArguments(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;

        var current = new StringBuilder();
        var inWord = false;
        char quote = '\0';
        foreach (var c in text)
        {
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                else
                    current.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                inWord = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inWord)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    inWord = false;
                }
            }
            else
            {
                current.Append(c);
                inWord = true;
            }
        }

        if (inWord)
            result.Add(current.ToString());
        return result;
    }

    /// <summary>One process on a pseudo terminal, exposed as a shell channel.</summary>
    private sealed class PtySession : IShellChannel
    {
        private readonly int _master;
        private readonly int _pid;
        private readonly Channel<byte[]> _input = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        private int _closed;
        private int _disposed;
        private readonly ChannelEvents _events;

        private PtySession(int master, int pid)
        {
            _master = master;
            _pid = pid;
            _events = new ChannelEvents(this);
        }

        public event Action<byte[]>? DataReceived
        {
            add => _events.AddData(value);
            remove => _events.RemoveData(value);
        }

        public event EventHandler? Closed
        {
            add => _events.AddClosed(value);
            remove => _events.RemoveClosed(value);
        }

        public static PtySession Start(LocalShellProfile profile, int columns, int rows, string? workingDirectory)
        {
            var master = Native.posix_openpt(Native.O_RDWR | Native.O_NOCTTY);
            if (master < 0)
                throw Fail("open a pseudo terminal");

            try
            {
                if (Native.grantpt(master) != 0 || Native.unlockpt(master) != 0)
                    throw Fail("prepare the pseudo terminal");
                Native.fcntl(master, Native.F_SETFD, Native.FD_CLOEXEC);
                var slave = SlaveName(master);
                SetSize(master, columns, rows);

                var argv = new List<string> { Path.GetFileName(profile.Executable) };
                argv.AddRange(SplitArguments(profile.Arguments));
                var pid = Spawn(profile.Executable, argv, Environment(profile), slave, workingDirectory);

                var session = new PtySession(master, pid);
                new Thread(session.ReadLoop) { IsBackground = true, Name = "pty-read" }.Start();
                _ = Task.Run(session.WriteLoop);
                return session;
            }
            catch
            {
                Native.close(master);
                throw;
            }
        }

        public void Write(byte[] data)
        {
            if (Volatile.Read(ref _closed) == 0)
                _input.Writer.TryWrite(data);
        }

        public void Resize(int columns, int rows)
        {
            if (Volatile.Read(ref _closed) == 0)
                SetSize(_master, columns, rows); // the kernel sends SIGWINCH to the foreground job
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _input.Writer.TryComplete();
            if (Volatile.Read(ref _closed) == 0)
            {
                // Like closing a terminal window: hang up the whole session.
                Native.kill(-_pid, Native.SIGHUP);
                Native.kill(_pid, Native.SIGHUP);
                for (var i = 0; i < 20 && Volatile.Read(ref _closed) == 0; i++)
                    await Task.Delay(50);
            }
        }

        private void ReadLoop()
        {
            var buffer = new byte[16384];
            try
            {
                while (true)
                {
                    var read = Native.read(_master, buffer, buffer.Length);
                    if (read < 0 && Marshal.GetLastPInvokeError() == Native.EINTR)
                        continue;
                    if (read <= 0)
                        break; // EOF, or EIO once every process on the slave side is gone

                    _events.RaiseData(buffer.AsSpan(0, (int)read).ToArray());
                }
            }
            finally
            {
                Volatile.Write(ref _closed, 1);
                _input.Writer.TryComplete();
                Native.waitpid(_pid, out _, 0);
                Native.close(_master);
                _events.RaiseClosed();
            }
        }

        private async Task WriteLoop()
        {
            await foreach (var data in _input.Reader.ReadAllAsync())
            {
                var offset = 0;
                while (offset < data.Length && Volatile.Read(ref _closed) == 0)
                {
                    var written = Native.write(_master, data[offset..], data.Length - offset);
                    if (written < 0)
                    {
                        if (Marshal.GetLastPInvokeError() == Native.EINTR)
                            continue;
                        return;
                    }
                    offset += (int)written;
                }
            }
        }

        private static string SlaveName(int master)
        {
            var buffer = new byte[256];
            var error = Native.ptsname_r(master, buffer, buffer.Length);
            if (error != 0)
                throw Fail("find the pseudo terminal");
            return Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0));
        }

        private static void SetSize(int fd, int columns, int rows)
        {
            var size = new Native.WinSize { Rows = (ushort)Math.Clamp(rows, 1, ushort.MaxValue), Columns = (ushort)Math.Clamp(columns, 1, ushort.MaxValue) };
            Native.ioctl(fd, Native.TIOCSWINSZ, ref size);
        }

        private static List<string> Environment(LocalShellProfile profile)
        {
            var variables = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
                variables[(string)entry.Key] = (string?)entry.Value ?? string.Empty;
            variables["TERM"] = "xterm-256color";
            variables["COLORTERM"] = "truecolor";
            variables["TERM_PROGRAM"] = "sshelfy";
            foreach (var (key, value) in profile.Environment ?? new Dictionary<string, string>())
                variables[key] = value;
            return variables.Select(v => $"{v.Key}={v.Value}").ToList();
        }

        private static int Spawn(string executable, List<string> argv, List<string> environment, string slave, string? workingDirectory)
        {
            var actions = Marshal.AllocHGlobal(Native.OpaqueSize);
            var attributes = Marshal.AllocHGlobal(Native.OpaqueSize);
            var signals = Marshal.AllocHGlobal(Native.OpaqueSize);
            var argvPointers = ToNative(argv);
            var envPointers = ToNative(environment);
            try
            {
                Clear(actions);
                Clear(attributes);
                Clear(signals);
                Check(Native.posix_spawn_file_actions_init(actions), "start the shell");
                Check(Native.posix_spawnattr_init(attributes), "start the shell");
                try
                {
                    // The child opens the slave after setsid(), so it becomes its controlling terminal.
                    Check(Native.posix_spawn_file_actions_addopen(actions, 0, slave, Native.O_RDWR, 0), "attach the terminal");
                    Check(Native.posix_spawn_file_actions_adddup2(actions, 0, 1), "attach the terminal");
                    Check(Native.posix_spawn_file_actions_adddup2(actions, 0, 2), "attach the terminal");
                    if (workingDirectory is { Length: > 0 } && Directory.Exists(workingDirectory))
                        TryChangeDirectory(actions, workingDirectory);

                    // .NET ignores SIGPIPE; ignored signals survive exec, so restore the default for the shell.
                    Native.sigemptyset(signals);
                    Native.sigaddset(signals, Native.SIGPIPE);
                    Check(Native.posix_spawnattr_setsigdefault(attributes, signals), "start the shell");
                    Native.sigemptyset(signals);
                    Check(Native.posix_spawnattr_setsigmask(attributes, signals), "start the shell");
                    Check(Native.posix_spawnattr_setflags(attributes, (short)(Native.POSIX_SPAWN_SETSID | Native.POSIX_SPAWN_SETSIGDEF | Native.POSIX_SPAWN_SETSIGMASK)), "start the shell");

                    var error = Native.posix_spawn(out var pid, executable, actions, attributes, argvPointers, envPointers);
                    if (error != 0)
                        throw new LocalShellException($"Could not start {executable}: {Marshal.GetPInvokeErrorMessage(error)}.");
                    return pid;
                }
                finally
                {
                    Native.posix_spawn_file_actions_destroy(actions);
                    Native.posix_spawnattr_destroy(attributes);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(actions);
                Marshal.FreeHGlobal(attributes);
                Marshal.FreeHGlobal(signals);
                FreeNative(argvPointers);
                FreeNative(envPointers);
            }
        }

        private static void TryChangeDirectory(IntPtr actions, string directory)
        {
            try
            {
                Native.posix_spawn_file_actions_addchdir_np(actions, directory);
            }
            catch (EntryPointNotFoundException)
            {
                // Old C library: the shell starts in the current directory.
            }
        }

        private static void Clear(IntPtr memory)
        {
            for (var i = 0; i < Native.OpaqueSize; i += 8)
                Marshal.WriteInt64(memory, i, 0);
        }

        private static IntPtr[] ToNative(List<string> values)
        {
            var pointers = new IntPtr[values.Count + 1];
            for (var i = 0; i < values.Count; i++)
                pointers[i] = Marshal.StringToCoTaskMemUTF8(values[i]);
            return pointers;
        }

        private static void FreeNative(IntPtr[] pointers)
        {
            foreach (var pointer in pointers)
            {
                if (pointer != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(pointer);
            }
        }

        private static void Check(int error, string what)
        {
            if (error != 0)
                throw new LocalShellException($"Could not {what}: {Marshal.GetPInvokeErrorMessage(error)}.");
        }

        private static LocalShellException Fail(string what) =>
            new($"Could not {what}: {Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError())}.");
    }

    private static class Native
    {
        private const string Libc = "libc";

        /// <summary>Bytes reserved for posix_spawn_file_actions_t, posix_spawnattr_t and sigset_t (all smaller on both systems).</summary>
        public const int OpaqueSize = 1024;

        public const int O_RDWR = 2;
        public const int EINTR = 4;
        public const int SIGHUP = 1;
        public const int SIGPIPE = 13;
        public const int F_SETFD = 2;
        public const int FD_CLOEXEC = 1;
        public const int POSIX_SPAWN_SETSIGDEF = 0x04;
        public const int POSIX_SPAWN_SETSIGMASK = 0x08;

        public static int O_NOCTTY => OperatingSystem.IsMacOS() ? 0x20000 : 0x100;

        public static int POSIX_SPAWN_SETSID => OperatingSystem.IsMacOS() ? 0x400 : 0x80;

        public static nuint TIOCSWINSZ => OperatingSystem.IsMacOS() ? 0x80087467 : 0x5414;

        [StructLayout(LayoutKind.Sequential)]
        public struct WinSize
        {
            public ushort Rows;
            public ushort Columns;
            public ushort XPixels;
            public ushort YPixels;
        }

        [DllImport(Libc, SetLastError = true)]
        public static extern int posix_openpt(int flags);

        [DllImport(Libc, SetLastError = true)]
        public static extern int grantpt(int fd);

        [DllImport(Libc, SetLastError = true)]
        public static extern int unlockpt(int fd);

        [DllImport(Libc)]
        public static extern int ptsname_r(int fd, [Out] byte[] buffer, nint length);

        [DllImport(Libc, SetLastError = true)]
        public static extern int ioctl(int fd, nuint request, ref WinSize size);

        [DllImport(Libc, SetLastError = true)]
        public static extern int fcntl(int fd, int command, int argument);

        [DllImport(Libc, SetLastError = true)]
        public static extern nint read(int fd, [Out] byte[] buffer, nint count);

        [DllImport(Libc, SetLastError = true)]
        public static extern nint write(int fd, byte[] buffer, nint count);

        [DllImport(Libc, SetLastError = true)]
        public static extern int close(int fd);

        [DllImport(Libc, SetLastError = true)]
        public static extern int kill(int pid, int signal);

        [DllImport(Libc, SetLastError = true)]
        public static extern int waitpid(int pid, out int status, int options);

        [DllImport(Libc)]
        public static extern int sigemptyset(IntPtr set);

        [DllImport(Libc)]
        public static extern int sigaddset(IntPtr set, int signal);

        [DllImport(Libc)]
        public static extern int posix_spawn_file_actions_init(IntPtr actions);

        [DllImport(Libc)]
        public static extern int posix_spawn_file_actions_destroy(IntPtr actions);

        [DllImport(Libc)]
        public static extern int posix_spawn_file_actions_addopen(IntPtr actions, int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

        [DllImport(Libc)]
        public static extern int posix_spawn_file_actions_adddup2(IntPtr actions, int fd, int newFd);

        [DllImport(Libc)]
        public static extern int posix_spawn_file_actions_addchdir_np(IntPtr actions, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

        [DllImport(Libc)]
        public static extern int posix_spawnattr_init(IntPtr attributes);

        [DllImport(Libc)]
        public static extern int posix_spawnattr_destroy(IntPtr attributes);

        [DllImport(Libc)]
        public static extern int posix_spawnattr_setflags(IntPtr attributes, short flags);

        [DllImport(Libc)]
        public static extern int posix_spawnattr_setsigdefault(IntPtr attributes, IntPtr signals);

        [DllImport(Libc)]
        public static extern int posix_spawnattr_setsigmask(IntPtr attributes, IntPtr signals);

        [DllImport(Libc)]
        public static extern int posix_spawn(out int pid, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr actions, IntPtr attributes, IntPtr[] argv, IntPtr[] envp);
    }
}
