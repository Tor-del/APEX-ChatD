using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using PluginSpeech = ApexChatd.Plugins.SpeechProvider;
using PluginVoiceInfo = ApexChatd.Plugins.Voice;
using System.Globalization;
using ScreenReader.Speech;
using Windows.Media.SpeechSynthesis;

namespace TwitchChatAgent;

internal partial class SpeechVoiceEditor : Window
{
    private sealed record ProviderChoice(string Name, SpeechProvider BuiltIn, string? Id = null, PluginSpeech? Plugin = null);
    private sealed record VoiceLanguage(string Code, string Name);
    private static readonly string[] Qwen3TtsLanguages = ["zh", "en", "ja", "ko", "de", "fr", "ru", "pt", "es", "it"];
    private readonly CancellationTokenSource catalogLifetime = new();
    private readonly HttpClient catalogHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SpeechVoiceProfile draft;
    private readonly Func<string, SpeechVoiceProfile, CancellationToken, Task> playSample;
    private CancellationTokenSource? samplePlayback;
    private IReadOnlyList<PluginVoiceInfo> pluginVoices = [];
    private bool loadingVoiceProfile;
    private bool closed;

    public SpeechVoiceProfile? Result { get; private set; }

    public SpeechVoiceEditor(Window owner, SpeechVoiceProfile profile, bool adding,
        IReadOnlyDictionary<string, PluginSpeech> extensions, Func<string, SpeechVoiceProfile, CancellationToken, Task> playSample)
    {
        this.playSample = playSample;
        draft = profile;
        InitializeComponent();
        Owner = owner;
        Title = Ui.T(adding ? "Добавить голос" : "Изменить голос");
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 64);
        SourceInitialized += (_, _) => ((App)Application.Current).Themes.ApplyTitleBar(this);
        Closed += (_, _) =>
        {
            closed = true;
            samplePlayback?.Cancel();
            catalogLifetime.Cancel();
            catalogLifetime.Dispose();
            catalogHttp.Dispose();
        };
        loadingVoiceProfile = true;
        try
        {
            VoiceProfileName.Text = profile.Name;
            VoiceProfileStatus.Text = "";
            SpeechSample.Text = Ui.XamlText("SpeechSamplePhrase");
            var choices = new List<ProviderChoice>
            {
                new(Ui.XamlText("WindowsVoice"), SpeechProvider.Windows),
                new(Ui.XamlText("CompatibleTtsProvider"), SpeechProvider.Compatible),
                new("ElevenLabs", SpeechProvider.ElevenLabs)
            };
            choices.AddRange(extensions.Select(item => new ProviderChoice(item.Value.Name,
                item.Key == SpeechVoiceProfile.EdgeProviderId ? SpeechProvider.Edge : SpeechProvider.Windows, item.Key, item.Value)));
            var choice = choices.FirstOrDefault(item => profile.ExtensionProviderId is { } id ? item.Id == id :
                item.Id is null && item.BuiltIn == profile.Provider);
            if (choice is null)
            {
                choice = new(Ui.F("Провайдер недоступен ({0})", profile.ExtensionProviderId), profile.Provider, profile.ExtensionProviderId);
                choices.Add(choice);
            }
            Engine.ItemsSource = choices;
            Engine.SelectedItem = choice;
            var windows = SpeechSynthesizer.AllVoices;
            var windowsLanguage = windows.FirstOrDefault(voice => voice.Id == profile.Voice)?.Language
                ?? windows.FirstOrDefault(voice => voice.Language.StartsWith(Ui.LanguageFamily + "-", StringComparison.OrdinalIgnoreCase))?.Language;
            PopulateLanguages(WindowsLanguage, windows.Select(voice => voice.Language), windowsLanguage);
            PopulateWindowsVoices(profile.Provider == SpeechProvider.Windows ? profile.Voice : null);
            TtsEndpoint.Text = profile.Endpoint;
            TtsVoicesEndpoint.Text = profile.VoicesEndpoint;
            TtsModel.Text = profile.Model;
            TtsVoice.Text = profile.Provider == SpeechProvider.Compatible ? profile.Voice : "alloy";
            TtsLanguage.ItemsSource = Qwen3TtsLanguages.Select(code => new VoiceLanguage(code, LanguageName(code)))
                .OrderBy(item => item.Name).ToArray();
            TtsLanguage.Text = profile.Provider == SpeechProvider.Compatible ? profile.Language ?? "" : "";
            TtsFormat.SelectedIndex = Enum.IsDefined(profile.Format) ? (int)profile.Format : 0;
            TtsAdditionalParametersEnabled.IsChecked = profile.AdditionalParametersEnabled;
            TtsAdditionalParametersJson.Text = profile.AdditionalParametersJson ?? "";
            TtsApiKey.Clear();
            ElevenLabsModel.ItemsSource = new[] { ElevenLabsSpeechClient.DefaultModel, "eleven_flash_v2_5", "eleven_turbo_v2_5", "eleven_v3" };
            ElevenLabsModel.Text = profile.Provider == SpeechProvider.ElevenLabs ? profile.Model : ElevenLabsSpeechClient.DefaultModel;
            ElevenLabsVoice.Text = profile.Provider == SpeechProvider.ElevenLabs ? profile.Voice : "";
            try
            {
                if (profile.Provider == SpeechProvider.ElevenLabs) ElevenLabsApiKey.Password = profile.ReadApiKey();
                else TtsApiKey.Password = profile.ReadApiKey();
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                VoiceProfileStatus.Text = Ui.T("Не удалось прочитать ключ TTS. Введите его заново.");
            }
            Rate.Value = profile.Rate;
            VoiceVolume.Value = profile.Volume;
            SpeechEffectChoice.SelectedIndex = Enum.IsDefined(profile.Effect) ? (int)profile.Effect : 0;
            SpeechEffectIntensity.Value = profile.Intensity;
            SpeechPitch.Value = profile.Pitch;
            SpeechFormant.Value = profile.Formant;
            SpeechRadioNoise.IsChecked = profile.RadioNoise;
            UpdateSpeechEffectVisibility();
        }
        finally
        {
            loadingVoiceProfile = false;
        }
        Engine.SelectionChanged += (_, _) => UpdateProfileProvider();
        TtsEndpoint.TextChanged += (_, _) => ResetCompatibleCatalogs();
        TtsApiKey.PasswordChanged += (_, _) => ResetCompatibleCatalogs();
        TtsVoicesEndpoint.TextChanged += (_, _) => ClearCatalog(TtsVoice, TtsVoicesStatus);
        TtsModel.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => ClearCatalog(TtsVoice, TtsVoicesStatus)));
        WindowsLanguage.SelectionChanged += (_, _) =>
        {
            if (!loadingVoiceProfile) PopulateWindowsVoices();
        };
        PluginLanguage.SelectionChanged += (_, _) =>
        {
            if (!loadingVoiceProfile) PopulatePluginVoices();
        };
        SpeechEffectChoice.SelectionChanged += (_, _) => UpdateSpeechEffectVisibility();
        Loaded += (_, _) => { UpdateProfileProvider(); VoiceProfileName.Focus(); };
    }

    private void SaveVoiceProfileClicked(object sender, RoutedEventArgs e)
    {
        if (ReadProfile() is not { } profile) return;
        Result = profile;
        DialogResult = true;
    }

    private async void ListenVoiceClicked(object sender, RoutedEventArgs e)
    {
        if (samplePlayback is not null)
        {
            samplePlayback.Cancel();
            return;
        }

        var text = SpeechSample.Text.Trim();
        if (text.Length == 0)
        {
            VoiceProfileStatus.Text = Ui.XamlText("EmptySpeechSample");
            SpeechSample.Focus();
            return;
        }
        if (ReadProfile() is not { } profile) return;

        using var cancellation = new CancellationTokenSource();
        samplePlayback = cancellation;
        ListenButton.Content = Ui.XamlText("StopSpeechSample");
        VoiceProfileStatus.Text = Ui.XamlText("PlayingSpeechSample");
        try
        {
            await playSample(text, profile, cancellation.Token);
            if (!closed) VoiceProfileStatus.Text = "";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!closed) VoiceProfileStatus.Text = "";
        }
        catch (Exception ex)
        {
            if (!closed) VoiceProfileStatus.Text = Ui.F("Не удалось воспроизвести пример: {0}", ex.Message);
        }
        finally
        {
            samplePlayback = null;
            if (!closed) ListenButton.Content = Ui.XamlText("ListenSpeechVoice");
        }
    }

    private ProviderChoice SelectedProvider => (ProviderChoice)Engine.SelectedItem;

    private SpeechVoiceProfile? ReadProfile()
    {
        try
        {
            var choice = SelectedProvider;
            var provider = choice.BuiltIn;
            var compatible = choice.Id is null && provider == SpeechProvider.Compatible;
            var endpoint = TtsEndpoint.Text.Trim();
            var model = provider == SpeechProvider.ElevenLabs ? ElevenLabsModel.Text.Trim() : CatalogSelection(TtsModel);
            var (voice, language, display) = choice.Id is not null
                ? ((PluginVoice.SelectedItem as PluginVoiceInfo)?.Id ?? PluginVoice.Text.Trim(), (string?)PluginLanguage.SelectedValue ?? "", (PluginVoice.SelectedItem as PluginVoiceInfo)?.Name ?? PluginVoice.Text.Trim())
                : provider switch
            {
                SpeechProvider.Windows when WindowsVoice.SelectedItem is VoiceInformation windows => (windows.Id, windows.Language, windows.DisplayName),
                SpeechProvider.Compatible => (CatalogSelection(TtsVoice), TtsLanguage.Text.Trim(), (TtsVoice.SelectedItem as CompatibleTtsCatalog.Entry)?.Name ?? CatalogSelection(TtsVoice)),
                SpeechProvider.ElevenLabs => (ReadElevenLabsVoiceId(), "", (ElevenLabsVoice.SelectedItem as ElevenLabsSpeechClient.Voice)?.Name ?? ReadElevenLabsVoiceId()),
                _ => ("", "", "")
            };
            if (string.IsNullOrEmpty(voice))
            {
                VoiceProfileStatus.Text = Ui.T("Выберите или укажите голос.");
                return null;
            }
            if (compatible &&
                (!Uri.TryCreate(endpoint, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(model)))
            {
                VoiceProfileStatus.Text = Ui.T("Укажите HTTP(S)-адрес и модель TTS.");
                return null;
            }
            if (choice.Id is null && provider == SpeechProvider.ElevenLabs &&
                (string.IsNullOrWhiteSpace(ElevenLabsApiKey.Password) || string.IsNullOrWhiteSpace(model)))
            {
                VoiceProfileStatus.Text = Ui.Translate("Введите ключ API и модель ElevenLabs.", "Enter the ElevenLabs API key and model.");
                return null;
            }
            var additionalParametersEnabled = compatible && TtsAdditionalParametersEnabled.IsChecked == true;
            var additionalParametersJson = compatible ? TtsAdditionalParametersJson.Text : "";
            if (additionalParametersEnabled)
            {
                try
                {
                    OpenAiSpeechClient.ValidateAdditionalParameters(additionalParametersJson);
                }
                catch (ArgumentException ex)
                {
                    VoiceProfileStatus.Text = ex.Message;
                    TtsAdditionalParametersJson.Focus();
                    return null;
                }
            }
            return draft with
            {
                Name = string.IsNullOrWhiteSpace(VoiceProfileName.Text) ? display : VoiceProfileName.Text.Trim(),
                Provider = provider, PluginProviderId = choice.Id, Voice = voice, Language = language,
                ProviderOptions = choice.Id is null ? "" : PluginOptions.Text,
                Endpoint = endpoint, Model = model, VoicesEndpoint = TtsVoicesEndpoint.Text.Trim(),
                AdditionalParametersEnabled = additionalParametersEnabled, AdditionalParametersJson = additionalParametersJson,
                Format = provider != SpeechProvider.ElevenLabs && TtsFormat.SelectedIndex >= 0
                    ? (SpeechAudioFormat)TtsFormat.SelectedIndex : SpeechAudioFormat.Mp3,
                ProtectedApiKey = choice.Id is not null ? "" : provider switch
                {
                    SpeechProvider.Compatible => SpeechVoiceProfile.ProtectApiKey(TtsApiKey.Password),
                    SpeechProvider.ElevenLabs => SpeechVoiceProfile.ProtectApiKey(ElevenLabsApiKey.Password),
                    _ => ""
                },
                Rate = (int)Rate.Value, Volume = (int)VoiceVolume.Value, Effect = (SpeechEffect)SpeechEffectChoice.SelectedIndex,
                Intensity = (int)SpeechEffectIntensity.Value, RadioNoise = SpeechRadioNoise.IsChecked == true,
                Pitch = (int)SpeechPitch.Value, Formant = (int)SpeechFormant.Value
            };
        }
        catch (CryptographicException ex)
        {
            VoiceProfileStatus.Text = Ui.F("Не удалось сохранить настройки: {0}", ex.Message);
            return null;
        }
    }

    private async void UpdateProfileProvider()
    {
        if (loadingVoiceProfile) return;
        var choice = SelectedProvider;
        WindowsVoiceOptions.Visibility = choice.Id is null && choice.BuiltIn == SpeechProvider.Windows ? Visibility.Visible : Visibility.Collapsed;
        CompatibleTtsOptions.Visibility = choice.Id is null && choice.BuiltIn == SpeechProvider.Compatible ? Visibility.Visible : Visibility.Collapsed;
        var elevenLabs = choice.Id is null && choice.BuiltIn == SpeechProvider.ElevenLabs;
        ElevenLabsOptions.Visibility = elevenLabs ? Visibility.Visible : Visibility.Collapsed;
        Rate.Minimum = elevenLabs ? -30 : -50;
        Rate.Maximum = elevenLabs ? 20 : 100;
        PluginVoiceOptions.Visibility = choice.Id is not null ? Visibility.Visible : Visibility.Collapsed;
        if (choice.Id is null) return;
        var existing = choice.Id == draft.ExtensionProviderId;
        try
        {
            var label = choice.Plugin?.OptionsLabel;
            PluginOptionsLabel.Text = label ?? "";
            PluginOptionsLabel.Visibility = PluginOptions.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
            PluginOptions.Text = existing ? draft.ProviderOptions : "";
            pluginVoices = choice.Plugin?.DefaultVoices ?? [];
            SetPluginLanguages(existing ? draft.Language : null, existing ? draft.Voice : null);
            PluginCatalogStatus.Text = "";
            if (choice.Plugin is null) return;
            var voices = await choice.Plugin.GetVoicesAsync(catalogLifetime.Token);
            if (closed || !ReferenceEquals(SelectedProvider, choice) || voices.Count == 0) return;
            var language = (string?)PluginLanguage.SelectedValue;
            var voice = PluginVoice.Text;
            pluginVoices = voices;
            SetPluginLanguages(language, voice);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex)
        {
            if (!closed && ReferenceEquals(SelectedProvider, choice))
                PluginCatalogStatus.Text = ex.Message;
        }
    }

    private string ReadElevenLabsVoiceId() =>
        (ElevenLabsVoice.SelectedItem as ElevenLabsSpeechClient.Voice)?.Id ?? ElevenLabsVoice.Text.Trim();

    private async void LoadElevenLabsVoicesClicked(object sender, RoutedEventArgs e)
    {
        var key = ElevenLabsApiKey.Password;
        LoadElevenLabsVoicesButton.IsEnabled = false;
        ElevenLabsCatalogStatus.Text = Ui.Translate("Загружаем голоса…", "Loading voices…");
        try
        {
            var voices = await new ElevenLabsSpeechClient(catalogHttp).GetVoicesAsync(key, catalogLifetime.Token);
            if (closed) return;
            if (ElevenLabsApiKey.Password != key)
            {
                ElevenLabsCatalogStatus.Text = "";
                return;
            }
            var preferred = ReadElevenLabsVoiceId();
            ElevenLabsVoice.ItemsSource = voices;
            ElevenLabsVoice.SelectedItem = voices.FirstOrDefault(voice => voice.Id == preferred);
            if (ElevenLabsVoice.SelectedItem is null) ElevenLabsVoice.Text = preferred;
            ElevenLabsCatalogStatus.Text = voices.Count == 0
                ? Ui.Translate("Голоса не найдены. Можно ввести Voice ID вручную.", "No voices found. You can enter a Voice ID manually.") : "";
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex)
        {
            if (!closed) ElevenLabsCatalogStatus.Text = ex is OperationCanceledException
                ? Ui.Translate("Истекло время загрузки голосов.", "Loading voices timed out.") : ex.Message;
        }
        finally
        {
            if (!closed) LoadElevenLabsVoicesButton.IsEnabled = true;
        }
    }

    private static string CatalogSelection(ComboBox selector) =>
        (selector.SelectedItem as CompatibleTtsCatalog.Entry)?.Id ?? selector.Text.Trim();

    private static void ClearCatalog(ComboBox selector, TextBlock status)
    {
        var value = CatalogSelection(selector);
        selector.ItemsSource = null;
        selector.Text = value;
        status.Text = "";
    }

    private void ResetCompatibleCatalogs()
    {
        ClearCatalog(TtsModel, TtsModelsStatus);
        ClearCatalog(TtsVoice, TtsVoicesStatus);
    }

    private async void LoadTtsModelsClicked(object sender, RoutedEventArgs e) => await LoadCompatibleCatalogAsync(models: true);
    private async void LoadTtsVoicesClicked(object sender, RoutedEventArgs e) => await LoadCompatibleCatalogAsync(models: false);

    private async Task LoadCompatibleCatalogAsync(bool models)
    {
        var button = models ? LoadTtsModelsButton : LoadTtsVoicesButton;
        var status = models ? TtsModelsStatus : TtsVoicesStatus;
        var selector = models ? TtsModel : TtsVoice;
        var endpoint = TtsEndpoint.Text.Trim();
        var voicesEndpoint = TtsVoicesEndpoint.Text.Trim();
        var key = TtsApiKey.Password;
        var model = CatalogSelection(TtsModel);
        bool Current() => !closed && endpoint == TtsEndpoint.Text.Trim() && key == TtsApiKey.Password &&
            (models || (voicesEndpoint == TtsVoicesEndpoint.Text.Trim() && model == CatalogSelection(TtsModel)));
        button.IsEnabled = false;
        status.Text = Ui.Translate("Загружаем список…", "Loading catalog…");
        try
        {
            var client = new CompatibleTtsCatalog(catalogHttp);
            var entries = models ? await client.GetModelsAsync(endpoint, key, catalogLifetime.Token)
                : await client.GetVoicesAsync(endpoint, voicesEndpoint, key, model, catalogLifetime.Token);
            if (!Current()) return;
            var preferred = CatalogSelection(selector);
            selector.ItemsSource = entries;
            selector.SelectedItem = entries.FirstOrDefault(item => item.Id == preferred);
            if (selector.SelectedItem is null) selector.Text = preferred;
            status.Text = entries.Count == 0
                ? Ui.Translate("Список пуст. Можно ввести значение вручную.", "The list is empty. You can enter the value manually.")
                : models
                    ? Ui.Translate("Выберите модель с поддержкой синтеза речи: список сервиса может содержать и другие модели.",
                        "Choose a model that supports text to speech: the service list may include other models.")
                    : "";
            if (entries.Count > 0) selector.IsDropDownOpen = true;
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex)
        {
            if (Current()) status.Text = ex is OperationCanceledException
                ? Ui.Translate("Истекло время загрузки списка.", "Loading the catalog timed out.") : ex.Message;
        }
        finally
        {
            if (!closed)
            {
                button.IsEnabled = true;
                if (!Current()) status.Text = "";
            }
        }
    }

    private static void PopulateLanguages(ComboBox selector, IEnumerable<string> locales, string? preferred)
    {
        selector.ItemsSource = locales.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(locale => new VoiceLanguage(locale, LanguageName(locale))).OrderBy(item => item.Name).ToArray();
        selector.SelectedValue = preferred;
        if (selector.SelectedIndex < 0) selector.SelectedIndex = 0;
    }

    private void PopulateWindowsVoices(string? preferred = null)
    {
        var locale = WindowsLanguage.SelectedValue as string;
        WindowsVoice.ItemsSource = SpeechSynthesizer.AllVoices.Where(voice => string.Equals(voice.Language, locale, StringComparison.OrdinalIgnoreCase)).ToArray();
        WindowsVoice.SelectedValue = preferred;
        if (WindowsVoice.SelectedIndex < 0 && string.IsNullOrEmpty(preferred)) WindowsVoice.SelectedIndex = 0;
    }

    private void SetPluginLanguages(string? language, string? voice)
    {
        loadingVoiceProfile = true;
        try
        {
            var locales = pluginVoices.Select(item => item.Language);
            if (!string.IsNullOrEmpty(language)) locales = locales.Append(language);
            var preferred = language ?? pluginVoices.FirstOrDefault(item =>
                item.Language.StartsWith(Ui.LanguageFamily + "-", StringComparison.OrdinalIgnoreCase))?.Language;
            PopulateLanguages(PluginLanguage, locales, preferred);
            PopulatePluginVoices(voice);
        }
        finally { loadingVoiceProfile = false; }
    }

    private void PopulatePluginVoices(string? preferred = null)
    {
        var locale = PluginLanguage.SelectedValue as string;
        var choices = pluginVoices.Where(voice => voice.Language == locale).OrderBy(voice => voice.Name).ToArray();
        PluginVoice.ItemsSource = choices;
        PluginVoice.SelectedItem = choices.FirstOrDefault(voice => voice.Id == preferred) ??
            (string.IsNullOrEmpty(preferred) ? choices.FirstOrDefault() : null);
        if (PluginVoice.SelectedItem is null) PluginVoice.Text = preferred ?? "";
    }

    private static string LanguageName(string locale)
    {
        try { return $"{CultureInfo.GetCultureInfo(locale).NativeName} ({locale})"; }
        catch (CultureNotFoundException) { return locale; }
    }

    private void UpdateSpeechEffectVisibility()
    {
        SpeechEffectControls.Visibility = SpeechEffectChoice.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        SpeechRadioNoise.Visibility = SpeechEffectChoice.SelectedIndex == (int)SpeechEffect.Radio
            ? Visibility.Visible : Visibility.Collapsed;
    }
}
