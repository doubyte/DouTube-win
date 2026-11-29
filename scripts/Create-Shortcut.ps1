param(
    [Parameter(Mandatory=$true)][string]$ExecutablePath,
    [Parameter(Mandatory=$true)][string]$ShortcutPath
)
$ErrorActionPreference = 'Stop'
$executable = (Resolve-Path -LiteralPath $ExecutablePath).Path
$shortcutFile = [System.IO.Path]::GetFullPath($ShortcutPath)
if ([System.IO.Path]::GetExtension($shortcutFile) -ne '.lnk') { throw 'ShortcutPath must end in .lnk.' }
$shell = New-Object -ComObject WScript.Shell
try {
    $shortcut = $shell.CreateShortcut($shortcutFile)
    $shortcut.TargetPath = $executable
    $shortcut.WorkingDirectory = Split-Path $executable -Parent
    $shortcut.IconLocation = $executable + ',0'
    $shortcut.Description = 'DouTube - WinUI 3'
    $shortcut.Save()
}
finally { [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null }

if (!('YouTubeShortcutProperties' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class YouTubeShortcutProperties
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr String;
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr context, uint flags, ref Guid iid, out IPropertyStore store);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant value);

    public static string SetAndVerify(string shortcutPath, string appId)
    {
        var iid = typeof(IPropertyStore).GUID;
        IPropertyStore store;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreFromParsingName(shortcutPath, IntPtr.Zero, 2, ref iid, out store));
        var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
        var value = new PropVariant { Type = 31, String = Marshal.StringToCoTaskMemUni(appId) };
        try
        {
            Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref value));
            Marshal.ThrowExceptionForHR(store.Commit());
            PropVariant result;
            Marshal.ThrowExceptionForHR(store.GetValue(ref key, out result));
            try { return result.Type == 31 ? Marshal.PtrToStringUni(result.String) : null; }
            finally { PropVariantClear(ref result); }
        }
        finally
        {
            PropVariantClear(ref value);
            Marshal.FinalReleaseComObject(store);
        }
    }
}
'@
}
$appId = [YouTubeShortcutProperties]::SetAndVerify($shortcutFile,'DouTube.App')
if ($appId -ne 'DouTube.App') { throw 'Taskbar shortcut identity verification failed.' }
Write-Output ('Created shortcut with verified taskbar identity: ' + $shortcutFile)
