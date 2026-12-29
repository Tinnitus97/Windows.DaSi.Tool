using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace WindowsDaSiTool.Services;

/// <summary>
/// What the taskbar shows right now - through UI Automation, like a screen
/// reader. Every button of a pinned or running program carries the
/// AutomationId "Appid: &lt;ID&gt;" (language independent, unlike its name
/// "Microsoft Edge pinned" / "... angeheftet").
///
/// Reason: after a restore the taskbar was empty while the log reported
/// success - Windows had not shown the restored entries. No registry value
/// says whether Windows shows them.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class TaskbarView
{
    /// <summary>
    /// The app IDs of the program buttons on the taskbar. null if the taskbar
    /// cannot be read (no taskbar, lock screen in front, no buttons found).
    /// </summary>
    public static HashSet<string>? AppIds()
    {
        var tray = FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return null;
        IUIAutomation? uia = null;
        IUIAutomationElement? taskbar = null;
        IUIAutomationElementArray? found = null;
        nint all = 0;
        try
        {
            uia = ComObjects.Create<IUIAutomation>(new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E"),   // CLSID_CUIAutomation
                                                   new Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"));  // IID_IUIAutomation
            taskbar = ComObjects.Wrap<IUIAutomationElement>(uia.ElementFromHandle(tray));
            all = uia.CreateTrueCondition();
            found = ComObjects.Wrap<IUIAutomationElementArray>(taskbar.FindAll(4 /* TreeScope_Descendants */, all));
            var count = found.get_Length();
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
            {
                var el = ComObjects.Wrap<IUIAutomationElement>(found.GetElement(i));
                try
                {
                    var id = el.get_CurrentAutomationId();
                    if (id is not null && id.StartsWith("Appid: ", StringComparison.OrdinalIgnoreCase))
                        result.Add(id["Appid: ".Length..].Trim());
                }
                finally { ComObjects.Release(el); }
            }
            return result.Count > 0 ? result : null;
        }
        catch { return null; }
        finally
        {
            ComObjects.Release(found);
            if (all != 0) Marshal.Release(all);
            ComObjects.Release(taskbar);
            ComObjects.Release(uia);
        }
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    // UI Automation (UIAutomationClient.h). The methods are in the interface's
    // order - that order IS the table COM calls through. Unused ones are only
    // placeholders that keep everything after them in its slot.

    [GeneratedComInterface]
    [Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE")]
    internal partial interface IUIAutomation
    {
        void CompareElements();
        void CompareRuntimeIds();
        void GetRootElement();
        nint ElementFromHandle(nint hwnd);   // IUIAutomationElement
        void ElementFromPoint();
        void GetFocusedElement();
        void GetRootElementBuildCache();
        void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache();
        void GetFocusedElementBuildCache();
        void CreateTreeWalker();
        void get_ControlViewWalker();
        void get_ContentViewWalker();
        void get_RawViewWalker();
        void get_RawViewCondition();
        void get_ControlViewCondition();
        void get_ContentViewCondition();
        void CreateCacheRequest();
        nint CreateTrueCondition();   // IUIAutomationCondition, only passed on
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E")]
    internal partial interface IUIAutomationElement
    {
        void SetFocus();
        void GetRuntimeId();
        void FindFirst();
        nint FindAll(int scope, nint condition);   // IUIAutomationElementArray
        void FindFirstBuildCache();
        void FindAllBuildCache();
        void BuildUpdatedCache();
        void GetCurrentPropertyValue();
        void GetCurrentPropertyValueEx();
        void GetCachedPropertyValue();
        void GetCachedPropertyValueEx();
        void GetCurrentPatternAs();
        void GetCachedPatternAs();
        void GetCurrentPattern();
        void GetCachedPattern();
        void GetCachedParent();
        void GetCachedChildren();
        void get_CurrentProcessId();
        void get_CurrentControlType();
        void get_CurrentLocalizedControlType();
        void get_CurrentName();
        void get_CurrentAcceleratorKey();
        void get_CurrentAccessKey();
        void get_CurrentHasKeyboardFocus();
        void get_CurrentIsKeyboardFocusable();
        void get_CurrentIsEnabled();
        string? get_CurrentAutomationId();
    }

    [GeneratedComInterface]
    [Guid("14314595-B4BC-4055-95F2-58F2E42C9855")]
    internal partial interface IUIAutomationElementArray
    {
        int get_Length();
        nint GetElement(int index);   // IUIAutomationElement
    }
}
