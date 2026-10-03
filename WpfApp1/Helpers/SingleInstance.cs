using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Keeps GoPresenter to one running copy per Windows session. The first copy owns a named mutex and
    /// listens on a named event; a later launch signals that event (so the running copy comes to the
    /// front) and exits before touching the databases or the output screens.
    /// </summary>
    internal static class SingleInstance
    {
        private const string Name = @"Local\GoPresenter.SingleInstance";

        private static Mutex? _mutex;
        private static bool _ownsMutex;
        private static EventWaitHandle? _showEvent;
        private static RegisteredWaitHandle? _showWait;

        /// <summary>
        /// Returns true when this is the only running copy. <paramref name="onActivateRequest"/> runs (on a
        /// thread-pool thread) each time another launch asks this copy to show itself.
        /// </summary>
        public static bool TryClaim(Action onActivateRequest)
        {
            _mutex = new Mutex(initiallyOwned: true, Name, out bool createdNew);
            _ownsMutex = createdNew;
            if (!_ownsMutex)
            {
                try { _ownsMutex = _mutex.WaitOne(0); }
                catch (AbandonedMutexException) { _ownsMutex = true; } // previous copy crashed — take over
            }

            if (!_ownsMutex)
            {
                _mutex.Dispose();
                _mutex = null;
                return false;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Name + ".Show");
            _showWait = ThreadPool.RegisterWaitForSingleObject(
                _showEvent, (_, _) => onActivateRequest(), null, Timeout.Infinite, executeOnlyOnce: false);
            return true;
        }

        /// <summary>Asks the running copy to come to the front.</summary>
        public static void ActivateExisting()
        {
            // Windows only lets the app the user just started hand foreground rights to another process.
            AllowSetForegroundWindow(ASFW_ANY);
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(Name + ".Show");
                showEvent.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // The running copy is still starting up; its window appears on its own.
            }
        }

        public static void BringToFront(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE); // restores to maximised if it was maximised
            window.Activate();
            SetForegroundWindow(hwnd);
        }

        public static void Release()
        {
            _showWait?.Unregister(null);
            _showEvent?.Dispose();
            if (_mutex != null && _ownsMutex)
            {
                try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            }
            _mutex?.Dispose();
        }

        private const int ASFW_ANY = -1;
        private const int SW_RESTORE = 9;

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmdShow);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    }
}
