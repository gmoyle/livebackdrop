using System.Diagnostics;
using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>Asks what's wrong, shows exactly what would be sent, and opens an email with it in the user's own mail app.</summary>
public sealed class RequestHelpForm : Form
{
    private readonly AppController _app;
    private readonly TextBox _problem = new() { AccessibleName = "What's going wrong?", Multiline = true, Width = 520, Height = 80, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
    private readonly TextBox _report = new() { AccessibleName = "The report", Multiline = true, ReadOnly = true, Width = 520, Height = 200, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font(FontFamily.GenericMonospace, 8.5f), Text = "Preparing the report…" };
    private readonly Button _email = new() { Text = "Open email", AutoSize = true, Enabled = false };

    public RequestHelpForm(AppController app)
    {
        _app = app;
        Text = "Request help";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        Label Para(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 3, 3, 8) };
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        col.Controls.Add(Ui.Caption("What's going wrong?"));
        col.Controls.Add(_problem);
        col.Controls.Add(Ui.Caption("The report that goes with it"));
        col.Controls.Add(_report);
        col.Controls.Add(Para("It has details of this PC and its cameras, your LiveBackdrop settings and the recent log. Passwords, keys and sign-in names are removed. Camera names and network addresses stay in, so look it over."));
        col.Controls.Add(Para($"Open email starts a message to {HelpRequest.Address} and copies the report. Paste it in with Ctrl+V. Nothing is sent until you press Send."));
        var cancel = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
        _email.Click += (_, _) => OpenEmail();
        col.Controls.Add(Ui.Row(_email, cancel));
        CancelButton = cancel;
        col.Location = new Point(Padding.Left, Padding.Top); // a form's padding only moves docked controls
        Controls.Add(col);
        Shown += async (_, _) =>
        {
            string text;
            try { text = await DiagnosticsReport.BuildAsync(_app); }
            catch (Exception ex) { text = "The report couldn't be made: " + ex.Message; }
            if (IsDisposed) return;
            _report.Text = text.ReplaceLineEndings("\r\n");
            _email.Enabled = true;
        };
    }

    private void OpenEmail()
    {
        string where = "";
        try { where = "\n\nThe report is also saved as\n" + DiagnosticsReport.CopyAndSave(_report.Text); }
        catch (Exception ex) { _app.Log.Warn("Saving the report failed: " + ex.Message); }
        try
        {
            var summary = _report.Text.Split("\r\n## Graphics")[0];
            Process.Start(new ProcessStartInfo(HelpRequest.MailLink(_problem.Text, Updater.Current.ToString(3), summary, "Ctrl+V")) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _app.Log.Warn("Opening the mail app failed: " + ex.Message);
            MessageBox.Show(this, $"Windows couldn't open an email app. The report is copied: paste it into an email to {HelpRequest.Address} yourself.{where}", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
