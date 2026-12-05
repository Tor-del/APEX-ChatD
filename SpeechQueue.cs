using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NAudio.CoreAudioApi;
using PluginSpeech = ApexChatd.Plugins.SpeechProvider;
using ScreenReader.Speech;
using Windows.Media.SpeechSynthesis;

namespace TwitchChatAgent;

internal sealed class SpeechQueue(Func<string, PluginSpeech?> findProvider, Action<string> status, Action voiceAssignmentsChanged)
{
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan VoiceCooldown = TimeSpan.FromSeconds(20);
    private readonly Queue<ChatMessage> pending = new();
    private readonly Dictionary<Guid, long> retryVoiceAfter = [];
    private static readonly HttpClient compatibleHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private CancellationTokenSource? current;
    private ChatMessage? currentMessage;
    private Guid? currentVoiceId;
    private IWavePlayer? output;
    private bool running;
    private bool paused;
    private bool previewing;
    private bool enabled;
    private string? lastError;
    private Settings options = new();
    private SpeechVoiceProfile[] randomVoices = [];

    public int Count => pending.Count;
    public bool Paused => paused;
    public bool IsEnabled => enabled;

    public bool IsVoiceAvailable(SpeechVoiceProfile profile) => profile.ExtensionProviderId is not { } id || findProvider(id) is not null;
    public bool CanUseVoice(SpeechVoiceProfile profile) => profile.Enabled && IsVoiceAvailable(profile);
    public bool CanChooseVoiceAtRandom(SpeechVoiceProfile profile) => profile.IncludeInRandomSelection && CanUseVoice(profile);

    public async Task PreviewAsync(string text, SpeechVoiceProfile profile, CancellationToken ct)
    {
        if (previewing) throw new InvalidOperationException(Ui.XamlText("PlayingSpeechSample"));
        ct.ThrowIfCancellationRequested();
        previewing = true;
        try
        {
            if (!paused) output?.Pause();
            await PlaySpeechAsync(text, options, profile, ct, ct, preview: true);
        }
        finally
        {
            previewing = false;
            if (enabled && !paused)
            {
                if (current?.IsCancellationRequested == false) output?.Play();
                Start();
            }
        }
    }

    private SpeechVoiceProfile? FindAssignedVoice(ChatMessage message)
    {
        if (options.PinSpeechVoice && message.UserId is { Length: > 0 } userId &&
            options.SpeechVoiceAssignments.TryGetValue(userId, out var assignment))
            return Array.Find(options.SpeechVoices, voice => voice.Id == assignment.VoiceId);

        return null;
    }

    private bool IsReady(SpeechVoiceProfile voice, HashSet<Guid>? attempted = null) =>
        (attempted is null || !attempted.Contains(voice.Id)) &&
        (!retryVoiceAfter.TryGetValue(voice.Id, out var retryAfter) || Environment.TickCount64 >= retryAfter);

    private SpeechVoiceProfile? PickRandomVoice(HashSet<Guid>? attempted = null)
    {
        var candidates = randomVoices.Where(voice => IsReady(voice, attempted)).ToArray();
        return candidates.Length == 0 ? null : candidates[Random.Shared.Next(candidates.Length)];
    }

    private void AssignVoiceToUser(ChatMessage message)
    {
        if (!options.PinSpeechVoice || message.UserId is not { Length: > 0 } userId)
            return;

        var assignments = options.SpeechVoiceAssignments;
        if (assignments.TryGetValue(userId, out var existing))
        {
            if (existing.Name == message.Name)
                return;
            assignments[userId] = existing with { Name = message.Name };
        }
        else if (PickRandomVoice() is { } voice)
        {
            assignments[userId] = new(message.Name, voice.Id);
        }
        else return;
        voiceAssignmentsChanged();
    }

    public void Configure(Settings settings)
    {
        var usableVoices = settings.SpeechVoices.Where(CanUseVoice).ToArray();
        foreach (var id in retryVoiceAfter.Keys)
            if (Array.Find(usableVoices, voice => voice.Id == id) != Array.Find(options.SpeechVoices, voice => voice.Id == id))
                retryVoiceAfter.Remove(id);
        options = settings with { SpeechVoices = usableVoices };
        randomVoices = options.SpeechVoices.Where(voice => voice.IncludeInRandomSelection).ToArray();
        lastError = null;
        enabled = settings.Speech && (randomVoices.Length > 0 || (options.PinSpeechVoice && options.SpeechVoices.Length > 0));
        if (!enabled)
        {
            pending.Clear();
            Skip();
            paused = false;
        }
        else if (currentVoiceId is { } id && !options.SpeechVoices.Any(voice => voice.Id == id))
            Skip();
        Report();
    }

    public void Add(ChatMessage message)
    {
        if (!enabled || (randomVoices.Length == 0 && FindAssignedVoice(message) is null))
            return;
        var filter = options.SpeechFilter;
        if (filter.Enabled)
        {
            if (string.IsNullOrWhiteSpace(filter.Prefix))
                return;
            var matches = message.Text.AsSpan().TrimStart().StartsWith(filter.Prefix, StringComparison.OrdinalIgnoreCase);
            if (matches == filter.Inverted)
                return;
        }

        var text = SpeechTextFilter.Prepare(message, options.SkipSpeechEmotes);
        if (string.IsNullOrWhiteSpace(text))
            return;
        AssignVoiceToUser(message);
        pending.Enqueue(text == message.Text ? message : message with { Text = text });
        Report();
        Start();
    }

    public void TogglePause()
    {
        if (!enabled)
            return;
        paused = !paused;
        if (paused)
            output?.Pause();
        else if (!previewing)
        {
            output?.Play();
            Start();
        }
        Report();
    }

    public void Skip() => current?.Cancel();

    public void Remove(Func<ChatMessage, bool> matches)
    {
        var count = pending.Count;
        for (int index = 0; index < count; index++)
        {
            var message = pending.Dequeue();
            if (!matches(message))
                pending.Enqueue(message);
        }

        if (currentMessage is not null && matches(currentMessage))
            Skip();
        Report();
    }

    public void Clear()
    {
        pending.Clear();
        Report();
    }

    private void Start()
    {
        if (!running && enabled && !paused && !previewing && pending.Count > 0)
            _ = DrainAsync();
    }

    private async Task DrainAsync()
    {
        running = true;
        try
        {
            while (enabled && !paused && !previewing && pending.TryDequeue(out var message))
            {
                using var cancellation = new CancellationTokenSource();
                current = cancellation;
                currentMessage = message;
                try
                {
                    lastError = null;
                    Report();
                    await SpeakWithRetryAsync(message, cancellation.Token);
                }
                catch (Exception) when (cancellation.IsCancellationRequested) { }
                finally
                {
                    current = null;
                    currentMessage = null;
                    currentVoiceId = null;
                }
            }
        }
        finally
        {
            running = false;
            Report();
        }
    }

    private async Task SpeakWithRetryAsync(ChatMessage message, CancellationToken ct)
    {
        var attempted = new HashSet<Guid>();
        SpeechVoiceProfile? firstFailure = null;
        string? error = null;
        for (var attempt = 0; attempt < (options.RetrySpeech ? 3 : 2); attempt++)
        {
            await WaitForPlaybackAsync(ct);
            var currentOptions = options;
            var assigned = FindAssignedVoice(message);
            var voice = assigned is not null && IsReady(assigned, attempted) ? assigned : PickRandomVoice(attempted);
            if (voice is null && attempt == 1 && currentOptions.RetrySpeech && firstFailure is { } retry &&
                (assigned == retry || randomVoices.Contains(retry)))
            {
                await Task.Delay(RetryDelay, ct);
                await WaitForPlaybackAsync(ct);
                currentOptions = options;
                if (currentOptions.RetrySpeech && (FindAssignedVoice(message) == retry || randomVoices.Contains(retry)))
                    voice = retry;
            }
            if (voice is null) break;

            attempted.Add(voice.Id);
            currentVoiceId = voice.Id;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(AttemptTimeout);
            var playbackStarted = false;
            try
            {
                var text = message.Text;
                if (currentOptions.ReadName && SpeechTextFilter.CleanForSpeech(message.Name) is { Length: > 0 } name)
                {
                    var phrase = SpeechTextFilter.CleanForSpeech(currentOptions.ReadNamePhrase);
                    text = phrase.Length == 0 ? $"{name}: {text}" : $"{name} {phrase} {text}";
                }
                await PlaySpeechAsync(text, currentOptions, voice, ct, timeout.Token, onPlaybackReady: () => playbackStarted = true);
                retryVoiceAfter.Remove(voice.Id);
                lastError = null;
                Report();
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                error = ex is OperationCanceledException && timeout.IsCancellationRequested
                    ? Ui.XamlText("SpeechAttemptTimedOut") : ex.Message;
                if (playbackStarted) break;
                firstFailure ??= voice;
                retryVoiceAfter[voice.Id] = Environment.TickCount64 + (long)VoiceCooldown.TotalMilliseconds;
            }
        }

        lastError = Ui.F("Сообщение пропущено ({0})", error ?? Ui.XamlText("NoReadySpeechVoices"));
        Report();
    }

    private async Task WaitForPlaybackAsync(CancellationToken ct)
    {
        while (paused || previewing)
            await Task.Delay(200, ct);
        ct.ThrowIfCancellationRequested();
    }

    private async Task PlaySpeechAsync(string text, Settings settings, SpeechVoiceProfile profile, CancellationToken ct,
        CancellationToken synthesisCt, bool preview = false, Action? onPlaybackReady = null)
    {
        synthesisCt.ThrowIfCancellationRequested();
        using var bytes = new MemoryStream();
        var format = SpeechAudioFormat.Wave;
        if (profile.ExtensionProviderId is { } id)
        {
            var provider = findProvider(id) ?? throw new InvalidOperationException(Ui.T("Провайдер недоступен."));
            var request = new ApexChatd.Plugins.SpeechRequest(text, profile.Voice, profile.Language, profile.Rate, profile.ProviderOptions);
            var result = await provider.SynthesizeAsync(request, bytes, synthesisCt).WaitAsync(synthesisCt);
            format = result switch
            {
                ApexChatd.Plugins.AudioFormat.Wave => SpeechAudioFormat.Wave,
                ApexChatd.Plugins.AudioFormat.Mp3 => SpeechAudioFormat.Mp3,
                _ => throw new InvalidDataException("Unsupported plugin audio format.")
            };
        }
        else if (profile.Provider == SpeechProvider.ElevenLabs)
        {
            format = SpeechAudioFormat.Mp3;
            await new ElevenLabsSpeechClient(compatibleHttp).SynthesizeAsync(text, profile.Voice, profile.Model,
                profile.ReadApiKey(), profile.Rate, bytes, synthesisCt);
        }
        else if (profile.Provider == SpeechProvider.Compatible)
        {
            using var client = new OpenAiSpeechClient(
                new(profile.Endpoint, profile.Model, profile.ReadApiKey(), profile.Format)
                {
                    AdditionalParametersJson = profile.AdditionalParametersEnabled ? profile.AdditionalParametersJson : null
                }, compatibleHttp);
            format = client.AudioFormat;
            var request = new SpeechRequest(text, profile.Voice, profile.Language, profile.Rate);
            await foreach (var chunk in client.StreamAsync(request, synthesisCt))
                await bytes.WriteAsync(chunk, synthesisCt);
        }
        else
        {
            using var synth = new SpeechSynthesizer();
            var voice = SpeechSynthesizer.AllVoices.FirstOrDefault(item => item.Id == profile.Voice);
            if (voice is not null)
                synth.Voice = voice;
            synth.Options.SpeakingRate = Math.Clamp(1 + profile.Rate / 100.0, 0.5, 2);
            using var audio = await synth.SynthesizeTextToStreamAsync(text).AsTask(synthesisCt);
            using var stream = audio.AsStreamForRead();
            await stream.CopyToAsync(bytes, synthesisCt);
        }

        synthesisCt.ThrowIfCancellationRequested();
        bytes.Position = 0;
        using WaveStream reader = format switch
        {
            SpeechAudioFormat.Mp3 => new Mp3FileReader(bytes),
            SpeechAudioFormat.Wave => new WaveFileReader(bytes),
            SpeechAudioFormat.Pcm => new RawSourceWaveStream(bytes, new WaveFormat(24000, 16, 1)),
            _ => throw new InvalidDataException("Unsupported speech audio format.")
        };
        var decoded = reader.ToSampleProvider();
        var pitch = profile.Pitch;
        var formant = profile.Formant;
        var fft = profile.Intensity > 0 && SpeechFftFilter.Supports(profile.Effect);
        var samples = fft || pitch != 0 || formant != 0
            ? await Task.Run(() => SpeechVoiceTransform.Apply(ApplyEffect(), pitch, formant, synthesisCt), synthesisCt)
            : ApplyEffect();
        synthesisCt.ThrowIfCancellationRequested();
        onPlaybackReady?.Invoke();
        using var device = AudioOutputDevices.Resolve(settings.AudioOutputId);
        using var player = new WasapiOut(device, AudioClientShareMode.Shared, true, 100);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStopped += (_, e) =>
        {
            if (e.Exception is null)
                finished.TrySetResult();
            else
                finished.TrySetException(e.Exception);
        };
        var gain = new VolumeSampleProvider(samples)
        {
            Volume = Math.Clamp(settings.Volume, 0, 100) * Math.Clamp(profile.Volume, 0, 200) / 10_000f
        };
        player.Init(gain.ToWaveProvider());
        synthesisCt.ThrowIfCancellationRequested();
        if (!preview) output = player;
        try
        {
            if (preview || (!paused && !previewing))
                player.Play();
            await finished.Task.WaitAsync(ct);
        }
        finally
        {
            if (!preview) output = null;
            player.Stop();
        }

        ISampleProvider ApplyEffect() => fft
            ? SpeechFftFilter.Apply(decoded, profile.Effect, profile.Intensity, synthesisCt)
            : SpeechEffectSampleProvider.Apply(decoded, profile.Effect, profile.Intensity, profile.RadioNoise);
    }

    private void Report() => status(Ui.F("В очереди: {0}", Count) + (paused ? Ui.T(" · Пауза") : "")
        + (lastError is null ? "" : Ui.F(" · Ошибка озвучивания: {0}", lastError)));
}

