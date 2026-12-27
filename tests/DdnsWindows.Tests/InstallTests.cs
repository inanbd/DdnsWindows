using DdnsWindows.Core;
using DdnsWindows.Core.Ipc;

namespace DdnsWindows.Tests;

public class InstallTests
{
    [Fact]
    public async Task The_installer_can_report_a_message()
    {
        await using var report = new InstallReport();
        await InstallReport.SendAsync(report.Name, "Der Ordner fehlt – ü");
        Assert.Equal("Der Ordner fehlt – ü", await report.GetMessageAsync());
    }

    [Fact]
    public async Task An_installer_that_says_nothing_leaves_no_message()
    {
        await using var report = new InstallReport();
        Assert.Null(await report.GetMessageAsync());
    }

    [Fact]
    public void Copying_the_program_replaces_old_files_and_includes_subfolders()
    {
        using var temp = new TempFolder();
        var source = Path.Combine(temp.Path, "a");
        var target = Path.Combine(temp.Path, "b");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(source, "x.dll"), "new");
        File.WriteAllText(Path.Combine(source, "sub", "y.dll"), "y");
        File.WriteAllText(Path.Combine(target, "x.dll"), "an older version");

        ProgramFolder.Copy(source, target);

        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "x.dll")));
        Assert.Equal("y", File.ReadAllText(Path.Combine(target, "sub", "y.dll")));
    }

    [Fact]
    public void User_folders_are_recognised()
    {
        var users = Path.GetFullPath("/Users");
        var sam = Path.Combine(users, "sam");
        Assert.True(ProgramFolder.IsInside(Path.Combine(sam, "Downloads", "DdnsWindows", "x.exe"), users));
        Assert.False(ProgramFolder.IsInside(Path.GetFullPath("/Users2/x.exe"), users));

        Assert.True(ProgramFolder.IsMixed(sam, users));
        Assert.True(ProgramFolder.IsMixed(Path.Combine(sam, "OneDrive", "Desktop"), users));
        Assert.False(ProgramFolder.IsMixed(Path.Combine(sam, "Downloads", "DdnsWindows"), users));
        Assert.False(ProgramFolder.IsMixed(Path.Combine(sam, "DdnsWindows"), users));
    }
}
