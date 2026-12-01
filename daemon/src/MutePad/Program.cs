namespace MutePad;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // One daemon per user session: two would fight over the serial port.
        using var single = new Mutex(initiallyOwned: true, @"Local\MutePadDaemon", out bool first);
        if (!first)
        {
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext());
    }
}
