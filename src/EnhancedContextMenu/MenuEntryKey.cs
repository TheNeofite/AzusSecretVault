using Dalamud.Game.Gui.ContextMenu;
using System.Reflection;

namespace AzusSecretVault.EnhancedContextMenu;

/// <summary>Identity of a context menu entry. The callback itself is not stored.</summary>
internal static class MenuEntryKey
{
    public const int MaxEntries = 2048;

    public static string MethodId(MethodInfo method) =>
        $"{method.Module.ModuleVersionId:N}:{method.MetadataToken}";

    public static string Callback(IMenuItem item)
    {
        try
        {
            var method = item.OnClicked?.Method;
            return method == null ? "none" : MethodId(method);
        }
        catch (InvalidOperationException)
        {
            return "dynamic";
        }
        catch (NotSupportedException)
        {
            return "dynamic";
        }
    }

    public static string Name(IMenuItem item) => item.Name?.TextValue ?? "";

    public static string Source(IMenuItem item)
    {
        try
        {
            return item.OnClicked?.Method.DeclaringType?.Assembly.GetName().Name ?? "Unknown";
        }
        catch (InvalidOperationException)
        {
            return "Unknown";
        }
        catch (NotSupportedException)
        {
            return "Unknown";
        }
    }
}
