using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ParcToolkit.Services;

/// <summary>Notification Windows en fin d'action. Un clic ramène l'application devant ; rien ne reste près de l'horloge ensuite.</summary>
public sealed class Notifier
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Data
    {
        public int Size; public IntPtr Window; public int Id; public int Flags; public int Message; public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public int Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public int InfoFlags; public Guid Guid; public IntPtr BalloonIcon;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(int message, ref Data data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int ExtractIconExW(string file, int index, out IntPtr large, out IntPtr small, int count);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    const int Callback = 0x8000 + 41, Add = 0, Delete = 2, Clicked = 0x405, Closed = 0x404, Hidden = 0x403, MouseUp = 0x202;
    readonly Window _window;
    IntPtr _handle, _large, _small;
    bool _shown;

    public Notifier(Window window)
    {
        _window = window;
        window.Activated += (_, _) => Remove();
        window.Closed += (_, _) => { Remove(); if (_large != IntPtr.Zero) DestroyIcon(_large); if (_small != IntPtr.Zero) DestroyIcon(_small); };
    }

    static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    Data Make() => new() { Size = Marshal.SizeOf<Data>(), Window = _handle, Id = 1, Tip = "", Info = "", Title = "" };

    /// <returns>false si Windows n'a pas accepté la notification.</returns>
    public bool Show(string title, string text)
    {
        if (_handle == IntPtr.Zero)
        {
            _handle = new WindowInteropHelper(_window).Handle;
            if (_handle == IntPtr.Zero) return false;
            HwndSource.FromHwnd(_handle)?.AddHook(Hook);
            if (Environment.ProcessPath is { } exe) ExtractIconExW(exe, 0, out _large, out _small, 1);
        }
        Remove();
        var d = Make();
        d.Flags = 0x1 | 0x2 | 0x4 | 0x10; // message, icône, bulle d'aide, notification
        d.Message = Callback; d.Icon = _small; d.BalloonIcon = _large;
        d.Tip = "Parc Toolkit"; d.Title = Cut(title, 63); d.Info = Cut(text, 255);
        d.InfoFlags = _large == IntPtr.Zero ? 1 : 0x4 | 0x20;
        return _shown = Shell_NotifyIconW(Add, ref d);
    }

    void Remove()
    {
        if (!_shown) return;
        _shown = false;
        var d = Make();
        Shell_NotifyIconW(Delete, ref d);
    }

    IntPtr Hook(IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != Callback) return IntPtr.Zero;
        handled = true;
        switch ((int)(l.ToInt64() & 0xFFFF))
        {
            case Clicked or MouseUp:
                if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                _window.Activate();
                Remove();
                break;
            case Closed or Hidden: Remove(); break;
        }
        return IntPtr.Zero;
    }
}
