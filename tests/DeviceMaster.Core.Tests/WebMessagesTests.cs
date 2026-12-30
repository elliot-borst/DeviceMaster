using DeviceMaster.Hub;

namespace DeviceMaster.Core.Tests;

/// <summary>
/// The design guide's messages and states on the web pages (#278): the guide's dialog, toast and banner from
/// <see cref="WebTheme"/>, never the browser's plain alert, confirm or prompt.
/// </summary>
public sealed class WebMessagesTests
{
    public static TheoryData<string> Pages => new() { HubDashboardPage.Html, AgentDashboardPage.Html, HubScreensPage.Html };

    [Theory]
    [MemberData(nameof(Pages))]
    public void NoPageUsesTheBrowsersPlainMessageBoxes(string html)
    {
        Assert.DoesNotContain("alert(", html);
        Assert.DoesNotContain("confirm(", html);
        Assert.DoesNotContain("prompt(", html);
        Assert.Contains(WebTheme.Script, html); // dmDialog, dmToast and dmBanner come with the theme
    }

    [Fact]
    public void TheDialogPutsTheActionFirstCancelLastAndFocusesCancelWhenDestroying()
    {
        var js = WebTheme.Script;
        Assert.Contains("""concat([{ label: "Cancel", value: null, cancel: true }])""", js);
        Assert.Contains("a.destroy ? \"dm-destroy\"", js);
        Assert.Contains("some(a => a.destroy) ? all[all.length - 1] : all[0]", js); // focus starts on Cancel
        Assert.Contains("e.key === \"Escape\"", js);
        Assert.Contains("width:min(420px,100%)", WebTheme.Css);
        Assert.Contains("background:rgba(0,0,0,.5)", WebTheme.Css);
        Assert.Contains("--solidred:#C42B1C", WebTheme.Css);
    }

    [Fact]
    public void ToastsLeaveAfterFiveSecondsOrTenWithAnActionAndWaitWhileHeld()
    {
        var js = WebTheme.Script;
        Assert.Contains("action ? 10000 : 5000", js);
        Assert.Contains("\"pointerenter\", () => hold(true)", js);
        Assert.Contains("\"focusin\", () => hold(true)", js);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void ErrorsAreNotToastsAndOfflineKeepsTheLastData(string html)
    {
        Assert.DoesNotContain("toast(\"Failed", html);
        Assert.DoesNotContain("hub not answering`", html);
        Assert.Contains("dmBanner(\"offline\"", html);
        Assert.Contains("Showing what it reported at", html);
    }
}
