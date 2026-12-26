using System.IO;
using System.Security;
using FancyADBMirror.Core;
using Microsoft.Win32;

namespace FancyADBMirror.App;

/// <summary>Хранилище автозапуска в HKCU\Software\Microsoft\Windows\CurrentVersion\Run (только текущий пользователь).</summary>
public sealed class WindowsRunStore : IAutostartStore
{
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly string _keyPath;

    public WindowsRunStore(string? keyPath = null) =>
        _keyPath = string.IsNullOrWhiteSpace(keyPath) ? DefaultRunKeyPath : keyPath;

    public string? GetValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: false);
        if (key is null) return null;
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value as string ?? value?.ToString();
    }

    public void SetValue(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true)
            ?? throw new IOException("Cannot open the current user's Run registry key.");
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}
