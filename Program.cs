namespace TouchMyPad;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, @"Local\TouchMyPad", out var firstInstance);
        ApplicationConfiguration.Initialize();
        if (!firstInstance)
        {
            MessageBox.Show("TouchMyPad 正在运行。可以从任务栏通知区域打开。", "TouchMyPad",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var form = new MainForm();
        Application.Run(form);
    }
}
