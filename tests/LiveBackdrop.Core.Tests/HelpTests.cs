using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

public class HelpTests
{
    [Fact]
    public void The_mail_link_carries_the_problem_and_the_summary()
    {
        var link = HelpRequest.MailLink("No camera & no picture", "0.8.0", "PC: Contoso 5\nrtsp://me:secret@192.0.2.5/live", "Ctrl+V");
        Assert.StartsWith($"mailto:{HelpRequest.Address}?subject=LiveBackdrop%200.8.0%3A%20help&body=", link);
        var body = Uri.UnescapeDataString(link[(link.IndexOf("&body=") + 6)..]);
        Assert.Contains("No camera & no picture", body);
        Assert.Contains("PC: Contoso 5", body);
        Assert.DoesNotContain("secret", body);
    }

    [Theory]
    [InlineData("x")]
    [InlineData("é")]
    [InlineData("😀")]
    public void The_mail_link_always_fits(string letter)
    {
        var lots = string.Concat(Enumerable.Repeat(letter, 5000));
        var link = HelpRequest.MailLink(lots, "0.8.0", lots, "Ctrl+V");
        Assert.True(link.Length <= HelpRequest.MaxLink);
        Assert.DoesNotContain("%EF%BF%BD", link); // no character cut in half
    }

    [Theory]
    [InlineData(true, true, true, "Let desktop apps access your camera")]
    [InlineData(false, true, false, "turned off or its driver isn't working")]
    [InlineData(false, true, true, "doesn't offer it to LiveBackdrop")]
    [InlineData(false, false, false, "doesn't see a camera")]
    public void Says_why_there_is_no_camera(bool blocked, bool has, bool working, string expected) =>
        Assert.Contains(expected, MissingCamera.Why(blocked, has ? new[] { new MissingCamera.Device("Webcam", working) } : Array.Empty<MissingCamera.Device>()));
}
