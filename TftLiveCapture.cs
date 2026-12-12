using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

internal static class TftLiveCapture
{
    public static void Run(RecognizeCrop recognize, string localName, TftSnapshotPublisher publisher)
    {
        using (var stop = new ManualResetEvent(false))
        {
            ConsoleCancelEventHandler cancel = (sender, args) =>
            {
                args.Cancel = true;
                stop.Set();
            };
            Console.CancelKeyPress += cancel;
            try
            {
                Console.Error.WriteLine("Waiting for a foreground TFT match with the supported HUD.");
                Run(recognize, localName, publisher, stop);
            }
            finally
            {
                Console.CancelKeyPress -= cancel;
            }
        }
    }

    internal static void Run(RecognizeCrop recognize, string localName, TftSnapshotPublisher publisher, WaitHandle stop)
    {
        // Per-monitor DPI awareness keeps client bounds in physical pixels.
        SetThreadDpiAwarenessContext(new IntPtr(-4));
        var clock = Stopwatch.StartNew();
        IntPtr lastWindow = IntPtr.Zero;
        int missingHud = 0;

        while (!stop.WaitOne(0))
        {
            long started = clock.ElapsedMilliseconds;
            IntPtr window = GetForegroundWindow();
            Point origin;
            if (lastWindow != IntPtr.Zero && !IsWindow(lastWindow))
            {
                lastWindow = IntPtr.Zero;
                publisher.Reset();
                missingHud = 0;
            }

            if (IsTftWindow(window) && TryGetCaptureOrigin(window, out origin))
            {
                if (window != lastWindow)
                {
                    lastWindow = window;
                    publisher.Reset();
                    missingHud = 0;
                }

                using (Bitmap image = Capture(window, origin))
                {
                    if (image != null)
                    {
                        int localRow = TftScreenshot.FindLocalRow(image);
                        string json = localRow < 0 ? null : TftScreenshot.Read(image, recognize, localRow, localName, false);
                        if (json != null)
                        {
                            missingHud = 0;
                            publisher.Publish(json);
                        }
                        else if (localRow < 0 && ++missingHud >= 5)
                            publisher.Reset();
                    }
                }
            }

            stop.WaitOne((int)Math.Max(0, 1000 - (clock.ElapsedMilliseconds - started)));
        }
    }

    private static bool IsTftWindow(IntPtr window)
    {
        uint pid;
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0)
            return false;
        try
        {
            using (Process process = Process.GetProcessById((int)pid))
                return string.Equals(process.ProcessName, "TFTClient", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(process.ProcessName, "TFTClient-Win64-Shipping", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(process.ProcessName, "League of Legends", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryGetCaptureOrigin(IntPtr window, out Point origin)
    {
        origin = Point.Empty;
        Rect bounds;
        return !IsIconic(window) && GetClientRect(window, out bounds) &&
               (bounds.Right == 1919 || bounds.Right == 1920) &&
               (bounds.Bottom == 1079 || bounds.Bottom == 1080) &&
               ClientToScreen(window, ref origin);
    }

    private static Bitmap Capture(IntPtr window, Point origin)
    {
        var image = new Bitmap(1919, 1079, PixelFormat.Format24bppRgb);
        bool captured = false;
        try
        {
            using (Graphics graphics = Graphics.FromImage(image))
                graphics.CopyFromScreen(origin, Point.Empty, image.Size);

            Point currentOrigin;
            captured = GetForegroundWindow() == window &&
                       TryGetCaptureOrigin(window, out currentOrigin) && origin == currentOrigin;
            return captured ? image : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
        finally
        {
            if (!captured)
                image.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr window, out Rect bounds);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr window, ref Point origin);
}
