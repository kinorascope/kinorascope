using Kinorascope.Infrastructure.Configuration;
using Shouldly;
using Xunit;

namespace Kinorascope.Infrastructure.Tests.FileSystem;

/// <summary>A data folder inside AppData is refused: the tools a Microsoft Store app starts would not see its files there.</summary>
public sealed class DataFolderAppDataTests
{
    private static readonly string?[] Roots = [@"C:\Users\Someone\AppData\Local", @"C:\Users\Someone\AppData\Roaming", @"C:\Users\Someone\AppData", null, ""];

    [Theory]
    [InlineData(@"C:\Users\Someone\AppData\Local\Kinorascope", true)]
    [InlineData(@"C:\Users\Someone\AppData\Roaming\Data\", true)]
    [InlineData(@"c:\users\someone\appdata\locallow\mm", true)]
    [InlineData(@"C:\Users\Someone\AppData", true)]
    [InlineData(@"C:\Users\Someone\AppDataBackup\Kinorascope", false)]
    [InlineData(@"C:\Users\Someone\Documents\Kinorascope", false)]
    [InlineData(@"F:\KinorascopeData", false)]
    [InlineData(@"relative\folder", false)]
    public void A_folder_inside_appdata_is_refused_and_one_beside_it_is_not(string folder, bool refused) =>
        DataFolderBootstrap.IsInsideAny(folder, Roots).ShouldBe(refused);

    [Fact]
    public void The_real_appdata_folders_of_this_user_are_refused()
    {
        DataFolderBootstrap.IsInsideAppData(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KinorascopeData")).ShouldBeTrue();
        DataFolderBootstrap.IsInsideAppData(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinorascopeData")).ShouldBeTrue();
        DataFolderBootstrap.IsInsideAppData(DataFolderLayout.ProposedRoot).ShouldBeFalse();
    }
}
