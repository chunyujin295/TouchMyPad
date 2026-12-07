namespace TouchMyPad;

internal static class Program
{
    internal static Icon AppIcon { get; } = new(typeof(Program), "AppIcon.ico");

    [STAThread]
    private static void Main(string[] args)
    {
        var startInTray = args.Contains(WindowsStartup.StartupArgument, StringComparer.OrdinalIgnoreCase);
        using var mutex = new Mutex(true, @"Local\TouchMyPad", out var firstInstance);
        if (!firstInstance && startInTray)
            return;

        ApplicationConfiguration.Initialize();
        if (!firstInstance)
        {
            MessageBox.Show("TouchMyPad 正在运行。可以从任务栏通知区域打开。", "TouchMyPad",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var appIcon = AppIcon;
        using var form = new MainForm();
        if (startInTray)
        {
            form.FormClosed += (_, _) => Application.ExitThread();
            Application.Run();
        }
        else
        {
            Application.Run(form);
        }
    }
}
