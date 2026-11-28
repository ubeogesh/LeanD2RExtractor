using System.Runtime.InteropServices;
using D2RExtractor.Services;

namespace D2RExtractor.Ui;

/// <summary>
/// A native TaskDialog with a progress bar and a Cancel button, shown while work runs on a
/// background thread.
///
/// <para>
/// Everything about the dialog happens on the thread that called <see cref="Run"/>: the work thread
/// only publishes its latest progress into a field, and the dialog's own timer (about every 200 ms)
/// reads it and updates the bar. No cross-thread window messages, no UI framework, and nothing a
/// NativeAOT build objects to.
/// </para>
/// </summary>
internal static unsafe class ProgressDialog
{
    // ---- Win32 ----------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogConfig
    {
        public uint cbSize;
        public IntPtr hwndParent;
        public IntPtr hInstance;
        public uint dwFlags;
        public uint dwCommonButtons;
        public IntPtr pszWindowTitle;
        public IntPtr hMainIcon;
        public IntPtr pszMainInstruction;
        public IntPtr pszContent;
        public uint cButtons;
        public IntPtr pButtons;
        public int nDefaultButton;
        public uint cRadioButtons;
        public IntPtr pRadioButtons;
        public int nDefaultRadioButton;
        public IntPtr pszVerificationText;
        public IntPtr pszExpandedInformation;
        public IntPtr pszExpandedControlText;
        public IntPtr pszCollapsedControlText;
        public IntPtr hFooterIcon;
        public IntPtr pszFooter;
        public IntPtr pfCallback;
        public IntPtr lpCallbackData;
        public uint cxWidth;
    }

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern int TaskDialogIndirect(TaskDialogConfig* config, int* button, int* radio, int* verification);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint msg, nuint wParam, nint lParam);

    private const uint FlagAllowCancel = 0x0008;
    private const uint FlagShowProgress = 0x0200;
    private const uint FlagShowMarquee = 0x0400;
    private const uint FlagCallbackTimer = 0x0800;
    private const uint FlagCanBeMinimized = 0x8000;
    private const uint CancelButton = 0x0008;
    private const int IdCancel = 2;

    private const uint NotifyCreated = 0, NotifyButtonClicked = 2, NotifyTimer = 4;

    private const uint ClickButton = 0x466;          // TDM_CLICK_BUTTON
    private const uint SetMarqueeBar = 0x467;        // TDM_SET_MARQUEE_PROGRESS_BAR
    private const uint SetBarRange = 0x469;          // TDM_SET_PROGRESS_BAR_RANGE
    private const uint SetBarPos = 0x46A;            // TDM_SET_PROGRESS_BAR_POS
    private const uint SetBarMarquee = 0x46B;        // TDM_SET_PROGRESS_BAR_MARQUEE
    private const uint UpdateElementText = 0x472;    // TDM_UPDATE_ELEMENT_TEXT
    private const int ElementContent = 0, ElementMainInstruction = 3;

    private const int BarMax = 1000;

    // ---- State shared with the callback (one dialog at a time) -------------------

    private static volatile SyncProgress? s_latest;
    private static volatile bool s_finished;
    private static volatile bool s_cancelRequested;
    private static CancellationTokenSource? s_cts;
    private static Action? s_startWork;
    private static bool s_marquee;
    private static string s_lastText = "";

    /// <summary>Latest-value progress sink: the work thread writes, the dialog's timer reads.</summary>
    private sealed class Sink : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => s_latest = value;
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a worker thread behind a progress dialog. Returns its
    /// result, or throws what it threw — <see cref="OperationCanceledException"/> if the person
    /// pressed Cancel.
    /// </summary>
    public static T Run<T>(string instruction, Func<IProgress<SyncProgress>, CancellationToken, T> work)
    {
        s_latest = null;
        s_finished = false;
        s_cancelRequested = false;
        s_marquee = true;
        s_lastText = "";
        s_cts = new CancellationTokenSource();

        T? result = default;
        Exception? failure = null;

        s_startWork = () => Task.Run(() =>
        {
            try { result = work(new Sink(), s_cts.Token); }
            catch (Exception ex) { failure = ex; }
            finally { s_finished = true; }
        });

        IntPtr title = Marshal.StringToHGlobalUni(Dialogs.Title);
        IntPtr main = Marshal.StringToHGlobalUni(instruction);
        IntPtr content = Marshal.StringToHGlobalUni("Starting…");

        try
        {
            var config = new TaskDialogConfig
            {
                cbSize = (uint)sizeof(TaskDialogConfig),
                dwFlags = FlagAllowCancel | FlagShowMarquee | FlagCallbackTimer | FlagCanBeMinimized,
                dwCommonButtons = CancelButton,
                pszWindowTitle = title,
                pszMainInstruction = main,
                pszContent = content,
                pfCallback = (IntPtr)(delegate* unmanaged<nint, uint, nuint, nint, nint, int>)&Callback,
                cxWidth = 260,   // dialog units: wide enough that paths do not wrap on every update
            };

            int hr = TaskDialogIndirect(&config, null, null, null);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        }
        finally
        {
            Marshal.FreeHGlobal(title);
            Marshal.FreeHGlobal(main);
            Marshal.FreeHGlobal(content);
        }

        // The dialog only closes once the worker has finished, so these are final.
        if (failure is not null) throw failure;
        s_cts.Token.ThrowIfCancellationRequested();
        return result!;
    }

    [UnmanagedCallersOnly]
    private static int Callback(nint hwnd, uint msg, nuint wParam, nint lParam, nint refData)
    {
        switch (msg)
        {
            case NotifyCreated:
                SendMessage(hwnd, SetBarMarquee, 1, 30);
                s_startWork!();
                break;

            case NotifyTimer:
                if (s_finished)
                {
                    SendMessage(hwnd, ClickButton, IdCancel, 0);   // closes: the button handler allows it now
                    break;
                }
                Refresh(hwnd);
                break;

            case NotifyButtonClicked:
                if (s_finished) return 0;                          // let it close

                // Cancel was pressed while work is running. Ask the worker to stop, and keep the dialog
                // up until it has — closing now would leave files half-written behind a gone window.
                if (!s_cancelRequested)
                {
                    s_cancelRequested = true;
                    s_cts!.Cancel();
                    SetText(hwnd, ElementContent, "Cancelling — finishing the current file…");
                }
                return 1;                                          // S_FALSE: do not close
        }

        return 0;
    }

    private static void Refresh(nint hwnd)
    {
        if (s_cancelRequested) return;

        SyncProgress? p = s_latest;
        if (p is null) return;

        (string text, double? fraction) = Describe(p);

        if (fraction is null)
        {
            if (!s_marquee) SetMarquee(hwnd, true);
        }
        else
        {
            if (s_marquee) SetMarquee(hwnd, false);
            SendMessage(hwnd, SetBarPos, (nuint)(fraction.Value * BarMax), 0);
        }

        if (text != s_lastText)
        {
            s_lastText = text;
            SetText(hwnd, ElementContent, text);
        }
    }

    private static (string Text, double? Fraction) Describe(SyncProgress p) => p.Phase switch
    {
        SyncPhase.Enumerating =>
            ("Reading the game's files. This can take a few minutes the first time on a Battle.net install.", null),

        SyncPhase.Comparing or SyncPhase.Verifying =>
            ($"{(p.Phase == SyncPhase.Verifying ? "Checking" : "Comparing")} files: {p.FilesProcessed:N0} of {p.TotalFiles:N0}",
             p.TotalFiles > 0 ? (double)p.FilesProcessed / p.TotalFiles : null),

        SyncPhase.Writing =>
            ($"Writing {p.FilesProcessed:N0} of {p.TotalFiles:N0} files — " +
             $"{Synchronizer.FormatBytes(p.BytesProcessed)} of {Synchronizer.FormatBytes(p.TotalBytes)}",
             p.TotalBytes > 0 ? (double)p.BytesProcessed / p.TotalBytes : null),

        SyncPhase.Removing =>
            ($"Removing files the game no longer has: {p.FilesProcessed:N0} of {p.TotalFiles:N0}",
             p.TotalFiles > 0 ? (double)p.FilesProcessed / p.TotalFiles : null),

        SyncPhase.Flagging =>
            ($"Updating file flags: {p.FilesProcessed:N0} of {p.TotalFiles:N0}",
             p.TotalFiles > 0 ? (double)p.FilesProcessed / p.TotalFiles : null),

        SyncPhase.CheckingLinks =>
            ($"Checking existing links: {p.FilesProcessed:N0} of about {p.TotalFiles:N0}",
             p.TotalFiles > 0 ? (double)p.FilesProcessed / p.TotalFiles : null),

        SyncPhase.Linking =>
            ($"Linking files into the destinations: {p.FilesProcessed:N0} of {p.TotalFiles:N0}",
             p.TotalFiles > 0 ? (double)p.FilesProcessed / p.TotalFiles : null),

        _ => ("", null),
    };

    private static void SetMarquee(nint hwnd, bool on)
    {
        s_marquee = on;
        if (on)
        {
            SendMessage(hwnd, SetMarqueeBar, 1, 0);
            SendMessage(hwnd, SetBarMarquee, 1, 30);
        }
        else
        {
            SendMessage(hwnd, SetBarMarquee, 0, 0);
            SendMessage(hwnd, SetMarqueeBar, 0, 0);
            SendMessage(hwnd, SetBarRange, 0, BarMax << 16);   // MAKELPARAM(0, BarMax)
        }
    }

    private static void SetText(nint hwnd, int element, string text)
    {
        IntPtr ptr = Marshal.StringToHGlobalUni(text);
        try { SendMessage(hwnd, UpdateElementText, (nuint)element, ptr); }
        finally { Marshal.FreeHGlobal(ptr); }
    }
}
