using Android.App;
using Android.Content;
using AUri = Android.Net.Uri;

namespace JarvisMobile.Tools;

/// <summary>Small helpers around Android intents and runtime permissions.</summary>
internal static class Droid
{
    public static Context Ctx => Platform.CurrentActivity ?? Platform.AppContext;

    public static void Start(Intent intent)
    {
        if (Ctx is not Activity) intent.AddFlags(ActivityFlags.NewTask);
        Ctx.StartActivity(intent);
    }

    public static bool TryStart(Intent intent)
    {
        try { Start(intent); return true; }
        catch (ActivityNotFoundException) { return false; }
    }

    public static bool OpenUri(string uri) => TryStart(new Intent(Intent.ActionView, AUri.Parse(uri)));

    /// <summary>Asks for a runtime permission if needed. Returns true when granted.</summary>
    public static async Task<bool> Ensure<T>() where T : Permissions.BasePermission, new()
    {
        var status = await Permissions.CheckStatusAsync<T>();
        if (status != PermissionStatus.Granted) status = await Permissions.RequestAsync<T>();
        return status == PermissionStatus.Granted;
    }
}

internal sealed class CallPhonePermission : Permissions.BasePlatformPermission
{
    public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
        [(Android.Manifest.Permission.CallPhone, true)];
}
