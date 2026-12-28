using Sshelfy.App.Services;

namespace Sshelfy.App.Tests;

public sealed class DataLocationTests
{
    [Fact]
    public void The_environment_wins_then_a_portable_folder_next_to_the_program_then_the_default()
    {
        var program = Path.Combine(Path.GetTempPath(), "sshelfy-program-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(program);
        try
        {
            Assert.Equal((null, false), DataLocation.Resolve(null, program));
            Assert.Equal((@"C:\Users\me\.sshelfy", false), DataLocation.Resolve(null, program, storeFolder: @"C:\Users\me\.sshelfy"));

            var portable = Path.Combine(program, DataLocation.PortableFolderName);
            Directory.CreateDirectory(portable);
            Assert.Equal((portable, true), DataLocation.Resolve(null, program));
            Assert.Equal((@"D:\elsewhere", false), DataLocation.Resolve(@"D:\elsewhere", program));
            Assert.Equal((@"D:\elsewhere", false), DataLocation.Resolve(@"D:\elsewhere", program, storeFolder: @"C:\Users\me\.sshelfy"));
        }
        finally
        {
            Directory.Delete(program, recursive: true);
        }
    }
}
