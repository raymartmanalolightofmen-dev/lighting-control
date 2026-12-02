using System.Runtime.InteropServices;
using System.Windows;

namespace LightingControl.App;

public partial class App : Application
{
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);

    protected override void OnStartup(StartupEventArgs e)
    {
        // 1 ms timer resolution so the output loop can hold a steady 44 fps.
        timeBeginPeriod(1);
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        timeEndPeriod(1);
        base.OnExit(e);
    }
}
