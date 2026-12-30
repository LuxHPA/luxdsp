// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxDsp.Sources;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// Playback of the streams of a music server on the LuxDSP players: one supervised actor per active player, which
/// holds the player's session with the source
/// </summary>
public sealed class PlaybackService
{
    #region Constants

    /// <summary>
    /// The source error of a player while no music server is configured
    /// </summary>
    private const string NoSource = "no_source";

    #endregion

    #region Static fields

    /// <summary>
    /// The longest wait for a stopped actor to end
    /// </summary>
    private static readonly TimeSpan s_actorStop = PipelineProcess.ProcessCleanupBudget + TimeSpan.FromSeconds(7);

    #endregion

    #region Fields

    /// <summary>
    /// The players
    /// </summary>
    private readonly PlayerRegistry _registry;

    /// <summary>
    /// The stored profiles
    /// </summary>
    private readonly ProfileRepository _profiles;

    /// <summary>
    /// The impulses the profiles read
    /// </summary>
    private readonly ImpulseLibrary _library;

    /// <summary>
    /// Computes the automatic headroom of a chain
    /// </summary>
    private readonly ResponseAnalyzer _analyzer;

    /// <summary>
    /// The verified sox_ng2 executable
    /// </summary>
    private readonly SoxEngine _sox;

    /// <summary>
    /// What the startup probe of its Vulkan device found
    /// </summary>
    private readonly VulkanEngine _vulkan;

    /// <summary>
    /// The source in force, which each new actor joins; <see langword="null"/> while no music server is configured
    /// </summary>
    private readonly Func<ISource?> _source;

    /// <summary>
    /// The runtime settings, followed while the service runs
    /// </summary>
    private readonly Watch<PlaybackSettings> _settings;

    /// <summary>
    /// The log of the actors
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The output of each player by its id, and the level of <see cref="_joinedSource"/> held on it
    /// </summary>
    private readonly Dictionary<string, OutputLevel> _outputs = new Dictionary<string, OutputLevel>();

    /// <summary>
    /// The source the last actor joined: the levels of another music server were not set on these outputs
    /// </summary>
    private ISource? _joinedSource;

    #endregion

    #region Constructor

    /// <summary>
    /// The playback of the players of <paramref name="registry"/> from the source <paramref name="source"/> gives
    /// </summary>
    /// <param name="registry">The players</param>
    /// <param name="profiles">The stored profiles</param>
    /// <param name="library">The impulses the profiles read</param>
    /// <param name="analyzer">Computes the automatic headroom of a chain</param>
    /// <param name="sox">The verified sox_ng2 executable</param>
    /// <param name="vulkan">What the startup probe of its Vulkan device found</param>
    /// <param name="source">
    /// The source in force, which each new actor joins for as long as it runs; <see langword="null"/> while no music
    /// server is configured, when the players stay connected without playing
    /// </param>
    /// <param name="settings">The runtime settings, followed while the service runs</param>
    /// <param name="logger">The log of the actors</param>
    public PlaybackService(
        PlayerRegistry registry,
        ProfileRepository profiles,
        ImpulseLibrary library,
        ResponseAnalyzer analyzer,
        SoxEngine sox,
        VulkanEngine vulkan,
        Func<ISource?> source,
        Watch<PlaybackSettings> settings,
        ILogger logger)
    {
        this._registry = registry;
        this._profiles = profiles;
        this._library = library;
        this._analyzer = analyzer;
        this._sox = sox;
        this._vulkan = vulkan;
        this._source = source;
        this._settings = settings;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Runs one actor per active player, restarting it when the player reconnects or the runtime settings change,
    /// until <paramref name="shutdown"/>
    /// </summary>
    /// <param name="shutdown">Stops the service and every actor</param>
    /// <returns>A task that completes once every actor has stopped</returns>
    public async Task RunAsync(CancellationToken shutdown)
    {
        long slotRevision = this._settings.Current.Value.Revision;
        PipelineSlots slots = new PipelineSlots((int)this._settings.Current.Value.MaxPipelines);
        Dictionary<ActorKey, RunningActor> actors = new Dictionary<ActorKey, RunningActor>();
        while (true)
        {
            (RegistrySnapshot snapshot, ulong lifecycleSeen) = this._registry.Lifecycle.Current;
            (PlaybackSettings current, ulong settingsSeen) = this._settings.Current;
            if (current.Revision != slotRevision)
            {
                slotRevision = current.Revision;
                slots.Resize((int)current.MaxPipelines);
            }

            HashSet<ActorKey> active = new HashSet<ActorKey>();
            foreach (ActivePlayer player in snapshot.Players)
                active.Add(new ActorKey(player.Id, player.Generation, current.Revision));
            foreach (ActorKey key in actors.Keys.Where(key => !active.Contains(key)).ToList())
            {
                RunningActor stale = actors[key];
                actors.Remove(key);
                await StopActorAsync(stale);
            }

            if (shutdown.IsCancellationRequested)
                break;

            // A change that arrived while stale actors stopped is applied first
            if (this._settings.Current.Value.Revision != current.Revision || this._registry.Lifecycle.Current.Value.Revision != snapshot.Revision)
                continue;

            foreach (ActivePlayer player in snapshot.Players)
            {
                ActorKey key = new ActorKey(player.Id, player.Generation, current.Revision);
                if (!actors.ContainsKey(key))
                    actors.Add(key, this.StartActor(player, current, slots, shutdown));
            }

            try
            {
                await Task.WhenAny(this._registry.Lifecycle.ChangedSince(lifecycleSeen), this._settings.ChangedSince(settingsSeen)).WaitAsync(shutdown);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        foreach (RunningActor actor in actors.Values)
            await StopActorAsync(actor);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Stops an actor and waits for it; past the wait it is left to stop on its own
    /// </summary>
    /// <param name="actor">The running actor</param>
    /// <returns>A task that completes once the actor has stopped or the wait has run out</returns>
    private static async Task StopActorAsync(RunningActor actor)
    {
        await actor.Cancel.CancelAsync();
        await actor.Task.WaitAsync(s_actorStop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (actor.Task.IsCompleted)
            actor.Cancel.Dispose();
    }

    /// <summary>
    /// Joins <paramref name="player"/> to the source in force, tells the player whether its volume goes back to
    /// the music server, and starts its actor. Without a source the player is marked <c>no_source</c> and gets no actor
    /// until the settings change
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="settings">The runtime settings the actor runs with</param>
    /// <param name="slots">The streams that may play at once</param>
    /// <param name="shutdown">Stops the service and every actor</param>
    /// <returns>The running actor</returns>
    private RunningActor StartActor(ActivePlayer player, PlaybackSettings settings, PipelineSlots slots, CancellationToken shutdown)
    {
        ISource? source = this._source();
        if (source is null)
        {
            this._registry.SetSourceStatus(player.Id, player.Generation, false, NoSource);
            PlaybackLog.NoSource(this._logger, player.Id);
            return new RunningActor(new CancellationTokenSource(), Task.CompletedTask);
        }

        if (source != this._joinedSource)
        {
            this._joinedSource = source;
            this._outputs.Clear();
        }
        if (!this._outputs.TryGetValue(player.Id, out OutputLevel? output))
        {
            output = new OutputLevel();
            this._outputs.Add(player.Id, output);
        }

        ISourcePlayer joined = source.Attach(player.Identity);
        try
        {
            player.Handle.MusicServerVolume(joined.VolumeReturn is not null, source.VolumeCurve);
        }
        catch (PlayerHandleException error)
        {
            PlaybackLog.MusicServerVolumeNotSent(this._logger, player.Id, error.Message);
        }

        CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        PlayerActor actor = new PlayerActor(
            player,
            this._registry,
            this._profiles,
            this._library,
            this._analyzer,
            new PlaybackEngines(this._sox, this._vulkan, settings.Engine),
            slots,
            joined,
            source.VolumeCurve,
            output,
            this._logger);
        Task task = Task.Run(async () =>
        {
            // Every log of the actor and of the tasks it starts names the player
            using IDisposable? scope = this._logger.BeginScope(new KeyValuePair<string, object?>[] { new KeyValuePair<string, object?>("player_id", player.Id) });
            try
            {
                await actor.RunAsync(cancel.Token);
            }
            catch (Exception error)
            {
                PlaybackLog.ActorStopped(this._logger, error.Message);
            }
        });
        return new RunningActor(cancel, task);
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// Identifies an actor: a change of the player id, the registry generation or the settings revision restarts it
    /// </summary>
    /// <param name="Id">The player id</param>
    /// <param name="Generation">The registry generation of the player</param>
    /// <param name="Revision">The revision of the runtime settings</param>
    private sealed record ActorKey(string Id, ulong Generation, long Revision);

    /// <summary>
    /// An actor that runs
    /// </summary>
    /// <param name="Cancel">Stops the actor</param>
    /// <param name="Task">The task of the actor</param>
    private sealed record RunningActor(CancellationTokenSource Cancel, Task Task);

    #endregion
}
