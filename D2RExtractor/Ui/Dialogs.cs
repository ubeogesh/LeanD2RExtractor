using System.Runtime.InteropServices;

namespace D2RExtractor.Ui;

/// <summary>Plain message boxes, straight from user32.</summary>
internal static class Dialogs
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr hwnd, string text, string caption, uint type);

    private const uint Ok = 0x0, OkCancel = 0x1, IconError = 0x10, IconWarning = 0x30, IconInfo = 0x40;
    private const int IdOk = 1;

    public const string Title = "Lean D2R Extractor";

    public static void Info(string text) => MessageBox(IntPtr.Zero, text, Title, Ok | IconInfo);

    public static void Error(string text) => MessageBox(IntPtr.Zero, text, Title, Ok | IconError);

    /// <summary>A warning the person can back out of. True means carry on.</summary>
    public static bool Confirm(string text) =>
        MessageBox(IntPtr.Zero, text, Title, OkCancel | IconWarning) == IdOk;
}
