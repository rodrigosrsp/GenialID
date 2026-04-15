using System;
using System.Runtime.InteropServices;

namespace GenialID
{
    internal sealed class TrayIconHost : IDisposable
    {
        private const int GWL_WNDPROC = -4;
        private const int WM_APP = 0x8000;
        private const int WM_TRAYICON = WM_APP + 1;
        private const int WM_COMMAND = 0x0111;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;

        private const uint NIM_ADD = 0x00000000;
        private const uint NIM_DELETE = 0x00000002;
        private const uint NIF_MESSAGE = 0x00000001;
        private const uint NIF_ICON = 0x00000002;
        private const uint NIF_TIP = 0x00000004;

        private const uint MF_STRING = 0x00000000;
        private const uint TPM_LEFTALIGN = 0x0000;
        private const uint TPM_BOTTOMALIGN = 0x0020;
        private const uint TPM_RIGHTBUTTON = 0x0002;

        private const int CmdOpenPanel = 1001;
        private const int CmdForceCheckin = 1002;
        private const int CmdCopyGenialId = 1003;
        private const int CmdRestartService = 1004;
        private const int CmdExit = 1005;

        private readonly IntPtr _hwnd;
        private readonly Action _openPanel;
        private readonly Action _forceCheckin;
        private readonly Action _copyGenialId;
        private readonly Action _restartService;
        private readonly Action _exit;

        private readonly WndProcDelegate _wndProcDelegate;
        private IntPtr _oldWndProc;
        private bool _disposed;

        private NOTIFYICONDATA _notifyIconData;

        public TrayIconHost(
            IntPtr hwnd,
            Action openPanel,
            Action forceCheckin,
            Action copyGenialId,
            Action restartService,
            Action exit)
        {
            _hwnd = hwnd;
            _openPanel = openPanel;
            _forceCheckin = forceCheckin;
            _copyGenialId = copyGenialId;
            _restartService = restartService;
            _exit = exit;

            _wndProcDelegate = WndProc;
            _oldWndProc = SetWindowLongPtrCompat(_hwnd, GWL_WNDPROC, Marshal.GetFunctionPointerForDelegate(_wndProcDelegate));

            _notifyIconData = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAYICON,
                hIcon = LoadIcon(IntPtr.Zero, (IntPtr)32512),
                szTip = "GenialHUB Agent"
            };

            Shell_NotifyIcon(NIM_ADD, ref _notifyIconData);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            try
            {
                Shell_NotifyIcon(NIM_DELETE, ref _notifyIconData);
            }
            catch
            {
            }

            try
            {
                if (_oldWndProc != IntPtr.Zero)
                {
                    SetWindowLongPtrCompat(_hwnd, GWL_WNDPROC, _oldWndProc);
                }
            }
            catch
            {
            }
        }

        private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_TRAYICON)
            {
                var eventCode = lParam.ToInt32();
                if (eventCode == WM_LBUTTONUP)
                {
                    _openPanel();
                    return IntPtr.Zero;
                }

                if (eventCode == WM_RBUTTONUP)
                {
                    ShowContextMenu();
                    return IntPtr.Zero;
                }
            }
            else if (msg == WM_COMMAND)
            {
                var command = (int)(wParam.ToInt64() & 0xFFFF);
                switch (command)
                {
                    case CmdOpenPanel:
                        _openPanel();
                        return IntPtr.Zero;
                    case CmdForceCheckin:
                        _forceCheckin();
                        return IntPtr.Zero;
                    case CmdCopyGenialId:
                        _copyGenialId();
                        return IntPtr.Zero;
                    case CmdRestartService:
                        _restartService();
                        return IntPtr.Zero;
                    case CmdExit:
                        _exit();
                        return IntPtr.Zero;
                }
            }

            return CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam);
        }

        private void ShowContextMenu()
        {
            var menu = CreatePopupMenu();
            if (menu == IntPtr.Zero)
            {
                return;
            }

            try
            {
                AppendMenu(menu, MF_STRING, (nuint)CmdOpenPanel, "Abrir painel");
                AppendMenu(menu, MF_STRING, (nuint)CmdForceCheckin, "Forçar check-in");
                AppendMenu(menu, MF_STRING, (nuint)CmdCopyGenialId, "Copiar GenialID");
                AppendMenu(menu, MF_STRING, (nuint)CmdRestartService, "Reiniciar serviço");
                AppendMenu(menu, MF_STRING, (nuint)CmdExit, "Sair");

                GetCursorPos(out var point);
                SetForegroundWindow(_hwnd);

                TrackPopupMenu(
                    menu,
                    TPM_LEFTALIGN | TPM_BOTTOMALIGN | TPM_RIGHTBUTTON,
                    point.X,
                    point.Y,
                    0,
                    _hwnd,
                    IntPtr.Zero);
            }
            finally
            {
                DestroyMenu(menu);
            }
        }

        private static IntPtr SetWindowLongPtrCompat(IntPtr hWnd, int nIndex, IntPtr newProc)
        {
            if (IntPtr.Size == 8)
            {
                return SetWindowLongPtr(hWnd, nIndex, newProc);
            }

            return SetWindowLong(hWnd, nIndex, newProc);
        }

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public uint uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", CharSet = CharSet.Unicode)]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", CharSet = CharSet.Unicode)]
        private static extern IntPtr SetWindowLong(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, nuint uIDNewItem, string lpNewItem);

        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);
    }
}
