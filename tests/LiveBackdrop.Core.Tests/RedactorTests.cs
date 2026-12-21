using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Tests;

public class RedactorTests
{
    [Theory]
    [InlineData("rtsp://admin:hunter2@192.168.1.20:554/live", "rtsp://[removed]@192.168.1.20:554/live")]
    [InlineData("wyze://192.168.1.40?uid=ABCDEF&enr=k3y%2F&mac=D03F27&model=HL_CAM4", "wyze://192.168.1.40?uid=[removed]&enr=[removed]&mac=D03F27&model=HL_CAM4")]
    [InlineData("Signing in as someone@example.com", "Signing in as [removed]")]
    [InlineData("token=abc123 failed", "token=[removed] failed")]
    [InlineData("http://cam/snap.jpg?user=x&password=pw", "http://cam/snap.jpg?user=x&password=[removed]")]
    [InlineData("Opening rtsp://192.168.1.20/live", "Opening rtsp://192.168.1.20/live")]
    public void Removes_credentials_from_text(string input, string expected) => Assert.Equal(expected, Redactor.Text(input));

    [Fact]
    public void Removes_secrets_from_settings()
    {
        var s = new AppSettings
        {
            Wyze = new WyzeAccount { Email = "me@example.com", ProtectedPassword = "ENCRYPTED-PW", ApiId = "id-123", ProtectedApiKey = "ENCRYPTED-KEY" },
            AwayMessage = "Back in 5",
        };
        s.Cameras.Add(new CameraDefinition { Name = "Porch", Address = "rtsp://admin:hunter2@10.0.0.5/live", Username = "admin", ProtectedPassword = "ENC" });
        s.Cameras.Add(new CameraDefinition { Name = "Yard", Kind = CameraKind.Wyze, Address = "wyze://10.0.0.6?uid=UID1&enr=SECRETKEY&mac=AA" });

        var json = Redactor.Json(SettingsStore.ToJson(s));
        foreach (var secret in new[] { "me@example.com", "ENCRYPTED-PW", "id-123", "ENCRYPTED-KEY", "hunter2", "\"admin\"", "ENC\"", "UID1", "SECRETKEY" })
            Assert.DoesNotContain(secret, json);
        Assert.Contains("Porch", json);        // names and settings stay
        Assert.Contains("Back in 5", json);
        Assert.Contains("10.0.0.5", json);
    }
}
