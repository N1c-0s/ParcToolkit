using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Windows.Security.Credentials.UI;

namespace ParcToolkit.Services;

public enum UnlockResult { Ok, Wrong, Cancelled, Unavailable, Blocked }

/// <summary>Vérifie que c'est bien l'utilisateur de la session : Windows Hello, sinon son mot de passe Windows. Rien n'est enregistré.</summary>
public static class SessionLock
{
    public static string Domain => Environment.UserDomainName;
    public static string User => Environment.UserName;
    public static string Account => $"{Domain}\\{User}";

    /// <summary>Code PIN, empreinte ou visage déjà configuré pour ce compte sur ce PC ?</summary>
    public static async Task<bool> HelloReadyAsync()
    {
        try { return await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available; }
        catch (Exception ex) when (ex is COMException or TypeLoadException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Fenêtre de Windows : l'application ne voit ni le code ni l'empreinte, seulement oui ou non.</summary>
    public static async Task<UnlockResult> HelloAsync(IntPtr window)
    {
        try
        {
            return await UserConsentVerifierInterop.RequestVerificationForWindowAsync(window, "Déverrouiller Parc Toolkit") switch
            {
                UserConsentVerificationResult.Verified => UnlockResult.Ok,
                UserConsentVerificationResult.Canceled => UnlockResult.Cancelled,
                UserConsentVerificationResult.RetriesExhausted => UnlockResult.Wrong,
                _ => UnlockResult.Unavailable,
            };
        }
        catch (Exception ex) when (ex is COMException or TypeLoadException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { return UnlockResult.Unavailable; }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool LogonUserW(string user, string domain, string password, int type, int provider, out IntPtr token);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    /// <summary>Contrôle un mot de passe auprès de Windows. Type « interactif » : fonctionne aussi hors du réseau, comme l'ouverture de session.</summary>
    public static (UnlockResult Result, string Message) CheckPassword(string domain, string user, string password)
    {
        if (password.Length == 0) return (UnlockResult.Cancelled, "Tapez votre mot de passe Windows.");
        if (LogonUserW(user, domain, password, 2, 0, out var token))
        {
            try
            {
                using var id = new WindowsIdentity(token);
                using var me = WindowsIdentity.GetCurrent();
                var asked = user.Equals(User, StringComparison.OrdinalIgnoreCase) && domain.Equals(Domain, StringComparison.OrdinalIgnoreCase);
                return !asked || Equals(id.User, me.User) ? (UnlockResult.Ok, "") : (UnlockResult.Wrong, "Ce compte n'est pas celui de la session.");
            }
            finally { CloseHandle(token); }
        }
        var e = Marshal.GetLastWin32Error();
        return e switch
        {
            1326 => (UnlockResult.Wrong, "Mot de passe incorrect."),
            // Windows ne donne ces deux réponses que si le mot de passe est le bon.
            1330 or 1907 => (UnlockResult.Ok, ""),
            1909 => (UnlockResult.Blocked, "Votre compte Windows est verrouillé. Faites-le débloquer dans l'Active Directory."),
            1311 or 1355 => (UnlockResult.Blocked, "Le domaine ne répond pas : le mot de passe ne peut pas être vérifié."),
            _ => (UnlockResult.Blocked, new Win32Exception(e).Message),
        };
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size; public uint Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput i);

    /// <summary>Temps écoulé depuis la dernière touche ou le dernier mouvement de souris sur ce PC.</summary>
    public static TimeSpan Idle()
    {
        var i = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref i) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - i.Time)) : TimeSpan.Zero;
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)] static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int info, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);

    /// <summary>Lancé avec un autre compte que celui de la session : son mot de passe vient d'être tapé.</summary>
    public static bool RunAsOther()
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 5, out var p, out _)) return false;
        try { var owner = Marshal.PtrToStringUni(p) ?? ""; return owner.Length > 0 && !owner.Equals(User, StringComparison.OrdinalIgnoreCase); }
        finally { WTSFreeMemory(p); }
    }

    delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread, EnumProc f, IntPtr p);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);

    /// <summary>Referme par « Annuler », sinon « Non », les boîtes de Windows restées ouvertes : personne ne doit pouvoir y répondre pendant le verrouillage.</summary>
    public static void CloseSystemDialogs() => EnumThreadWindows(GetCurrentThreadId(), (h, _) =>
    {
        var s = new StringBuilder(64);
        GetClassNameW(h, s, 64);
        if (s.ToString() == "#32770") { foreach (var answer in new[] { 2, 7 }) PostMessageW(h, 0x111, new IntPtr(answer), IntPtr.Zero); PostMessageW(h, 0x10, IntPtr.Zero, IntPtr.Zero); }
        return true;
    }, IntPtr.Zero);
}
