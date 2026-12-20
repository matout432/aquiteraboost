using System.Diagnostics;
using System.Globalization;
using System.Windows;
using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Security;
using CommunityToolkit.Mvvm.Input;

namespace Aquitera.GameBooster.UI.ViewModels;

/// <summary>Language choice: <see cref="Code"/> is what is saved (system | en | fr).</summary>
public sealed record LanguageOption(string Code, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Settings page: interface language, administrator start and update check. The language applies at the next start,
/// because every page builds its text once; "Restart now" relaunches Aquitera with the same rights.
/// </summary>
public sealed class SettingsViewModel : PageViewModel
{
    private readonly AppServices _s;
    private LanguageOption _selectedLanguage;

    public SettingsViewModel(AppServices s, UpdateViewModel updates)
    {
        _s = s;
        Updates = updates;
        var windowsLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == L.French ? "Français" : "English";
        Languages =
        [
            new LanguageOption("system", L.F("Same as Windows ({0})", windowsLanguage)),
            new LanguageOption(L.English, "English"),
            new LanguageOption(L.French, "Français"),
        ];
        var saved = s.Settings.Get(AppServices.LanguageSetting);
        _selectedLanguage = Languages.FirstOrDefault(l => l.Code == saved) ?? Languages[0];
        RestartCommand = new RelayCommand(Restart);
        OpenDataFolderCommand = new RelayCommand(() =>
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_s.DataDirectory}\"") { UseShellExecute = true })?.Dispose());
    }

    public override string Title => L.T("Settings");
    public override string Glyph => "\uE713";

    public UpdateViewModel Updates { get; }
    public IReadOnlyList<LanguageOption> Languages { get; }
    public IRelayCommand RestartCommand { get; }
    public IRelayCommand OpenDataFolderCommand { get; }
    public string DataDirectory => _s.DataDirectory;

    public LanguageOption SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (value is null || !SetProperty(ref _selectedLanguage, value)) return;
            _s.Settings.Set(AppServices.LanguageSetting, value.Code);
            _s.Logger.Info($"UI language setting changed to {value.Code}");
            OnPropertyChanged(nameof(RestartNeeded));
        }
    }

    /// <summary>True when the saved choice differs from the language this window was built in.</summary>
    public bool RestartNeeded => L.Resolve(_selectedLanguage.Code) != L.Language;

    /// <summary>Ask for administrator rights (UAC) every time Aquitera starts.</summary>
    public bool StartAsAdmin
    {
        get => _s.StartAsAdmin;
        set
        {
            _s.StartAsAdmin = value;
            OnPropertyChanged();
            _s.Log(value ? L.T("Aquitera will ask for administrator rights when it starts.") : L.T("Aquitera will start as a standard user."));
        }
    }

    private void Restart()
    {
        if (Environment.ProcessPath is not { } exe) return;
        var args = ElevatedRelaunch.StripInternal(Environment.GetCommandLineArgs().Skip(1).ToList());
        // A --lang override (snapshot runs) would hide the new choice.
        var lang = args.IndexOf("--lang");
        if (lang >= 0) args.RemoveRange(lang, Math.Min(2, args.Count - lang));
        if (ElevatedRelaunch.RestartSameLevel(exe, args, out var message))
        {
            _s.Logger.Info($"Restarting to apply the language: {message}");
            Application.Current.Shutdown();
            return;
        }
        _s.Logger.Warn($"Restart failed: {message}");
        MessageBox.Show(Application.Current.MainWindow, message, "Aquitera", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
