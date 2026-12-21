using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LiveBackdrop.Mac.UI;

/// <summary>Message boxes and prompts (Avalonia has none built in).</summary>
internal static class Dialogs
{
    public static async Task<bool> ConfirmAsync(Window? owner, string title, string text, string ok = "OK", string cancel = "Cancel")
        => await ChooseAsync(owner, title, text, ok, cancel) == 0;

    public static Task InfoAsync(Window? owner, string title, string text) => ChooseAsync(owner, title, text, "OK");

    /// <summary>Shows the buttons given; returns the index of the one clicked (-1 if closed).</summary>
    public static async Task<int> ChooseAsync(Window? owner, string title, string text, params string[] buttons)
    {
        int result = -1;
        var win = Build(title, out var body, out var row);
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
        // Mac order: the main button on the right, Cancel to its left.
        for (int i = buttons.Length - 1; i >= 0; i--)
        {
            int index = i;
            var b = new Button { Content = buttons[i], IsDefault = i == 0, IsCancel = i == buttons.Length - 1 && buttons.Length > 1 };
            b.Click += (_, _) => { result = index; win.Close(); };
            row.Children.Add(b);
        }
        await Show(win, owner);
        return result;
    }

    public static async Task<string?> PromptAsync(Window? owner, string title, string label, string initial)
    {
        string? result = null;
        var win = Build(title, out var body, out var row);
        var box = new TextBox { Text = initial, Width = 320 };
        Avalonia.Automation.AutomationProperties.SetName(box, label.TrimEnd(':'));
        body.Children.Add(new TextBlock { Text = label });
        body.Children.Add(box);
        var ok = new Button { Content = "OK", IsDefault = true };
        ok.Click += (_, _) => { result = box.Text; win.Close(); };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => win.Close();
        row.Children.Add(cancel);
        row.Children.Add(ok);
        win.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await Show(win, owner);
        return result;
    }

    private static Window Build(string title, out StackPanel body, out StackPanel buttons)
    {
        body = new StackPanel { Spacing = 8 };
        buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = { body, buttons } };
        return new Window
        {
            Title = title, Content = root, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, MinWidth = 320,
        };
    }

    private static Task Show(Window win, Window? owner)
    {
        if (owner is { IsVisible: true }) return win.ShowDialog(owner);
        var done = new TaskCompletionSource();
        win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        win.Closed += (_, _) => done.TrySetResult();
        win.Show();
        win.Activate();
        return done.Task;
    }
}
