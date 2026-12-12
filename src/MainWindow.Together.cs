using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using NAudio.Wave;
using Resona.Models;
using Resona.Social;

namespace Resona;

/// <summary>
/// Mode "Ecoute a deux" integre au lecteur normal : quand une session est connectee, le lecteur de l'app (barre du bas, mini lecteur,
/// grosse cover), la page File d'attente et le panneau Up next ne montrent / ne pilotent plus le son local mais le son partage.
/// Lecture, pause, suivant, barre de progression : tout est relaye par ListenService (et donc synchronise avec l'ami).
///
/// File d'attente : la file normale n'est jamais modifiee ni re-enregistree pendant la session (SaveManualQueue ne fait rien) :
/// SavedQueueIds garde donc la file d'avant la connexion, relue a la sortie de la session ou au relancement de l'app.
/// Pendant la session, _manualQueue est le MIROIR de la file commune (un Track de remplacement par element, Id = "tg:" + uid).
/// </summary>
public sealed partial class MainWindow
{
    private const string TogetherIdPrefix = "tg:";
    private const string TogetherPreviewPrefix = "tgf:";   // son "a venir" annonce par l'ami (Driver) : affichage seulement, jamais joue d'ici
    private readonly Dictionary<string, Track> _togetherPreviewTracks = new();   // uid -> Track d'affichage (stables : evite de reconstruire la liste a chaque message)

    private bool _togetherActive;
    private bool _togetherAutoAdvance;       // vrai uniquement pendant un enchainement automatique (PlayTrack ne doit pas "prendre la main")
    private string? _togetherShownUid;       // uid du son actuellement affiche dans le lecteur
    private Track? _preTogetherTrack;        // son local affiche avant la session (restaure a la sortie)
    private readonly Dictionary<string, Track> _togetherTracks = new();   // uid -> Track affichable (file d'attente, lecteur)
    private string? _togetherPendingUid;     // uid d'un son de l'ami dont l'affichage attend sa pochette (evite la pochette par defaut puis le changement)
    private int _togetherIdleIconToken;  // invalide l'icone "lecture" differee quand un son demarre entre-temps
    private long _togetherSeekTick;          // instant (TickCount64) du dernier deplacement manuel dans la barre, 0 = aucun
    private double _togetherSeekTargetSec;   // position visee par ce deplacement (secondes)
    private int _togetherSeekAckCount;       // compteur de deplacements confirmes au moment du clic (quand c'est l'ami qui diffuse)
    private string? _togetherFlaggedPath;    // fichier de MON son actuellement marque "en lecture" (IsPlaying) dans les listes pendant la session
    private bool _preTogetherFlagged;        // le son local d'avant la session etait marque "en lecture" (a remettre en sortant)

    private static string TG(string fr, string en) => Strings.Current.IsFr ? fr : en;

    /// <summary>Appele une fois au demarrage (constructeur).</summary>
    private void InitTogether()
    {
        var svc = ListenService.Instance;
        svc.SessionChanged += connected => DispatcherQueue.TryEnqueue(() => OnTogetherSession(connected));
        svc.StateChanged += () => DispatcherQueue.TryEnqueue(OnTogetherState);
        svc.ReactionReceived += (from, emoji, title) => DispatcherQueue.TryEnqueue(() => ShowTogetherReaction(from, emoji, title));
        svc.FallbackAdvance = TogetherAutoAdvance;
        svc.RepeatModeProvider = () => (int)_playbackMode;   // mode de lecture commun : le mien est annonce a la connexion si c'est moi qui invite
        svc.RepeatModeReceived += mode => DispatcherQueue.TryEnqueue(() => ApplyRemotePlaybackMode(mode));
        FriendsService.Instance.Changed += () => DispatcherQueue.TryEnqueue(UpdateListenBadge);   // pastille sur "À deux" : demandes d'ami / invitations en attente
        FriendsService.Instance.IncomingArrived += inc => DispatcherQueue.TryEnqueue(() => ShowIncomingToast(inc));   // bulle Accepter / Refuser
        svc.Notification += (title, text) => DispatcherQueue.TryEnqueue(() => ShowAppToast(title, text));   // signes, invitations, demandes d'ami : visibles depuis n'importe quelle page
        svc.FileRequestPending += (uid, who, label) => DispatcherQueue.TryEnqueue(() => ShowDownloadRequestToast(uid, who, label));   // l'ami veut telecharger un de mes sons : bulle Autoriser / Refuser
        svc.FileRequestCancelled += uid => DispatcherQueue.TryEnqueue(() => CloseDownloadRequestToast(uid));
        svc.FileDownloadProgress += (title, done, total) => DispatcherQueue.TryEnqueue(() => UpdateDownloadProgressToast(title, done, total));   // je telecharge un son de l'ami : bulle de progression
        svc.FileDownloadEnded += () => DispatcherQueue.TryEnqueue(CloseDownloadProgressToast);
        svc.CoverReceived += (uid, path) => DispatcherQueue.TryEnqueue(() => OnTogetherCover(uid, path));
        // Le son partage suit le volume du lecteur normal (pas de reglage de volume propre a l'ecoute a deux).
        svc.SetMasterVolume(((RangeBase)VolumeSlider).Value / 100.0);
        ((RangeBase)VolumeSlider).ValueChanged += (s, e) => svc.SetMasterVolume(e.NewValue / 100.0);
        // Clic droit sur la pochette / les textes du lecteur : pour un son de l'ami (absent de ma bibliotheque), seul le menu Reactions est propose.
        ((UIElement)NowPlayingCoverBorder).RightTapped += (s, e) => TryShowTogetherReactionsOnlyMenu(e);
        if (NowPlayingTextContainer != null) ((UIElement)NowPlayingTextContainer).RightTapped += (s, e) => TryShowTogetherReactionsOnlyMenu(e);
        svc.RestoreFxIfPending();   // session terminee brutalement : remet le mode soiree / saut des silences d'avant
    }

    /// <summary>Le service a change le mode soiree / saut des silences (session commune) : met a jour les interrupteurs de la page Parametres.</summary>
    public void RefreshSettingsAudioUi() => SettingsPageInstance?.RefreshAudioProcessingUi();

    public bool IsTogetherActive => _togetherActive;

    /// <summary>Son de l'ami affiche dans le lecteur : pas de menu complet (le fichier n'est pas chez moi), uniquement les reactions. Renvoie vrai si le menu est affiche.</summary>
    private bool TryShowTogetherReactionsOnlyMenu(Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (!_togetherActive) return false;
        Track? cur = _nowPlayingTrack;
        if (cur == null) return false;
        // Mon propre son (dans ma bibliotheque) : le menu complet habituel s'applique deja.
        bool inLibrary = _library.Any(t => t.Id == App.NowPlayingId)
            || (!string.IsNullOrEmpty(App.NowPlayingFilePath) && _library.Any(t => string.Equals(t.FilePath, App.NowPlayingFilePath, StringComparison.OrdinalIgnoreCase)));
        if (inLibrary) return false;
        var menu = new MenuFlyout();
        AddTogetherReactionsMenu(menu, cur);
        if (menu.Items.Count == 0) return false;
        e.Handled = true;
        menu.ShowAt((UIElement)NowPlayingCoverBorder, e.GetPosition((UIElement)NowPlayingCoverBorder));
        return true;
    }

    // ---- Entree / sortie de session -------------------------------------------------------------------------------------

    private void OnTogetherSession(bool connected)
    {
        if (connected == _togetherActive) { OnTogetherState(); return; }
        if (connected) EnterTogether(); else ExitTogether();
    }

    private void EnterTogether()
    {
        SaveManualQueue();                       // derniere sauvegarde de la file normale AVANT de passer en mode Together
        _preTogetherTrack = _nowPlayingTrack;
        _preTogetherFlagged = _preTogetherTrack != null && _preTogetherTrack.IsPlaying && !string.IsNullOrEmpty(_preTogetherTrack.FilePath);
        if (_preTogetherFlagged) SetIsPlayingByPath(_preTogetherTrack!.FilePath, false);   // le moteur local est mis en pause : ce son n'est plus celui qui joue
        PauseLocalPlaybackForTogether();
        _togetherActive = true;
        SetDiscordTogetherControl(true);   // Discord : la presence suit le son partage
        _togetherShownUid = null;
        _togetherTracks.Clear();
        _togetherSeedList = (_queue == null || _queue.Count == 0) ? BuildTogetherSeedList() : null;   // jamais rien lance : une liste au hasard pour avoir une suite
        _manualQueue.Clear();
        SyncTogetherQueue(force: true);
        OnTogetherState();
        _queuePageInstance?.RefreshTogetherBanner();
    }

    /// <summary>
    /// Quelqu'un entre en session sans avoir jamais lance de son (aucune liste de lecture) : il n'aurait aucune suite a annoncer dans Up next ni a enchainer.
    /// On lui tire donc au hasard une liste de sons de sa bibliotheque ; elle devient sa liste de lecture quand c'est son tour (voir TogetherAutoAdvance).
    /// </summary>
    private List<Track>? _togetherSeedList;

    private List<Track>? BuildTogetherSeedList()
    {
        if (_library == null || _library.Count == 0) return null;
        var pool = _library.Where(t => !string.IsNullOrEmpty(t.FilePath)).ToList();
        var picked = new List<Track>();
        while (pool.Count > 0 && picked.Count < 30)
        {
            int i = Random.Shared.Next(pool.Count);
            var t = pool[i];
            pool.RemoveAt(i);
            if (File.Exists(t.FilePath)) picked.Add(t);
        }
        return picked.Count > 0 ? picked : null;
    }

    private bool _togetherLastPlaying;   // derniere icone lecture/pause affichee pendant la session (pour reprendre l'ecoute en local a la sortie)

    private void ExitTogether()
    {
        // Ce qui etait affiche juste avant la fin de session : s'il s'agit d'un de MES sons, on le reprend en local, a la meme position.
        Track? sessionTrack = _nowPlayingTrack;
        double sessionPosSec = ((RangeBase)ProgressSlider).Value;
        bool sessionWasPlaying = _togetherLastPlaying;
        Track? resumeTrack = null;
        if (sessionTrack != null && !string.IsNullOrEmpty(sessionTrack.FilePath) && System.IO.File.Exists(sessionTrack.FilePath)
            && !sessionTrack.Id.StartsWith(TogetherPreviewPrefix, StringComparison.Ordinal))
            resumeTrack = _library.FirstOrDefault(t => string.Equals(t.FilePath, sessionTrack.FilePath, StringComparison.OrdinalIgnoreCase));

        _togetherActive = false;
        SetDiscordTogetherControl(false);
        _togetherShownUid = null;
        _togetherPendingUid = null;
        _togetherSeekTick = 0;
        _togetherTracks.Clear();
        _togetherPreviewTracks.Clear();
        _togetherSeedList = null;
        RestoreManualQueue();                    // relit SavedQueueIds (jamais modifie pendant la session) et rafraichit la page File d'attente
        if (_togetherFlaggedPath != null) { SetIsPlayingByPath(_togetherFlaggedPath, false); _togetherFlaggedPath = null; }
        if (_preTogetherFlagged && _preTogetherTrack != null && !string.IsNullOrEmpty(_preTogetherTrack.FilePath)) SetIsPlayingByPath(_preTogetherTrack.FilePath, true);
        _preTogetherFlagged = false;
        if (_preTogetherTrack != null) ApplyNowPlayingUi(_preTogetherTrack, playing: false);
        else SetTogetherPlayIcon(false);
        NotifyPagesNowPlaying();
        TogetherReactionLayer?.Children.Clear();
        UpdateUpNextPanel();
        _queuePageInstance?.RefreshTogetherBanner();
        if (resumeTrack != null) ResumeLocalAfterTogether(resumeTrack, sessionPosSec, sessionWasPlaying);
        else App.DiscordRpc?.UpdatePresence(_preTogetherTrack, isPlaying: false);   // fin de session sans reprise : plus de compteur (rien / son en pause)
    }

    /// <summary>Fin de session : le son en cours (le mien) continue dans le lecteur normal, a la meme position, en lecture ou en pause comme dans la session.</summary>
    private void ResumeLocalAfterTogether(Track track, double posSec, bool play)
    {
        try
        {
            // Reprise a la position de la session, en lecture ou en pause : le moteur demarre directement a cet endroit (et en pause si besoin),
            // sans passer par un bref son au debut.
            _resumeForPath = track.FilePath;
            _resumeStartAt = (posSec > 1.0 && posSec < track.Duration.TotalSeconds - 1.0) ? TimeSpan.FromSeconds(posSec) : null;
            _resumeStartPaused = !play;
            PlayTrack(track, _library);
            int tries = 0;
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(120);
            timer.IsRepeating = true;
            timer.Tick += (s, e) =>
            {
                tries++;
                try
                {
                    var eng = App.AudioEngine;
                    bool ready = !_togetherActive && !_trackLoading && eng.CurrentTrack != null
                        && string.Equals(eng.CurrentTrack.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase) && eng.TotalDuration.TotalSeconds > 0;
                    if (!ready && tries < 60) return;
                    timer.Stop();
                    if (!ready || _togetherActive) return;
                    if (!play) SetTogetherPlayIcon(false);   // le son a demarre en pause (startPaused) : l'icone doit le dire
                }
                catch { timer.Stop(); }
            };
            timer.Start();
        }
        catch (Exception ex) { try { System.Diagnostics.Debug.WriteLine(ex.ToString()); } catch { } }
    }

    /// <summary>Met en pause le son local (le moteur principal reste intact, il reprendra apres la session).</summary>
    public void PauseLocalPlaybackForTogether()
    {
        try { if (App.AudioEngine.State == PlaybackState.Playing) App.AudioEngine.Pause(); } catch { }
    }

    // ---- Etat partage -> interface ---------------------------------------------------------------------------------------

    private void OnTogetherState()
    {
        if (!_togetherActive) return;
        var svc = ListenService.Instance;
        SyncTogetherQueue(force: false);

        var cur = svc.Current;
        string? uid = cur?.Uid;
        if (uid != _togetherShownUid)
        {
            _togetherShownUid = uid;
            _togetherSeekTick = 0;
            _togetherPendingUid = null;
            if (cur != null)
            {
                var shown = TogetherTrackFor(cur);
                if (string.IsNullOrEmpty(shown.CoverArtPath) && !svc.IsMine(cur))
                {
                    // Son de l'ami dont la pochette n'est pas encore arrivee : on attend un peu pour afficher directement la bonne
                    // (sinon pochette par defaut, puis changement). Si elle n'arrive pas, on affiche sans.
                    string waitUid = cur.Uid;
                    _togetherPendingUid = waitUid;
                    var timer = DispatcherQueue.CreateTimer();
                    timer.Interval = TimeSpan.FromMilliseconds(1000);
                    timer.IsRepeating = false;
                    timer.Tick += (s, e) => { timer.Stop(); FlushTogetherPending(waitUid); };
                    timer.Start();
                }
                else ApplyNowPlayingUi(shown, playing: !svc.IsPaused);
            }
        }
        if (cur != null) { _togetherIdleIconToken++; SetTogetherPlayIcon(!svc.IsPaused); }
        else
        {
            // Entre deux sons (fin du son, le suivant n'a pas encore demarre) : on garde l'icone telle quelle un instant au lieu de montrer
            // "lecture" puis "pause" (clignotement). Si rien ne repart, l'icone passe en "lecture".
            int token = ++_togetherIdleIconToken;
            var iconTimer = DispatcherQueue.CreateTimer();
            iconTimer.Interval = TimeSpan.FromMilliseconds(900);
            iconTimer.IsRepeating = false;
            iconTimer.Tick += (s, e) =>
            {
                iconTimer.Stop();
                if (token == _togetherIdleIconToken && _togetherActive && ListenService.Instance.Current == null) SetTogetherPlayIcon(false);
            };
            iconTimer.Start();
        }
        ApplyTogetherUpNext();
        SyncTogetherIsPlaying();
        UpdateDiscordTogether(force: false);
    }

    /// <summary>
    /// Marque "en lecture" (Track.IsPlaying : surbrillance + barres animees sur la cover) MON son dans les listes de sons quand c'est lui qui est diffuse :
    /// en session PlayTrack n'est pas appele (le moteur local est en pause), donc rien ne le faisait. Un son de l'ami n'est dans aucune de mes listes.
    /// </summary>
    private void SyncTogetherIsPlaying()
    {
        var svc = ListenService.Instance;
        var cur = svc.Current;
        string? want = null;
        if (cur != null && svc.TryGetLocalTrack(cur.Uid, out var lt) && lt != null && !string.IsNullOrEmpty(lt.FilePath)) want = lt.FilePath;
        if (string.Equals(want, _togetherFlaggedPath, StringComparison.Ordinal)) return;
        if (_togetherFlaggedPath != null) SetIsPlayingByPath(_togetherFlaggedPath, false);
        _togetherFlaggedPath = want;
        if (want != null) SetIsPlayingByPath(want, true);
        NotifyPagesNowPlaying();
    }

    /// <summary>Meme marquage que UpdateIsPlayingGlobally (sans toucher a SMTC / au lecteur systeme).</summary>
    private void SetIsPlayingByPath(string filePath, bool isPlaying)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        try
        {
            foreach (Track t in _library.Where(x => x.FilePath == filePath)) t.IsPlaying = isPlaying;
            if (_queue != null) foreach (Track t in _queue.Where(x => x.FilePath == filePath)) t.IsPlaying = isPlaying;
            if (_libraryPageInstance != null) foreach (Track t in _libraryPageInstance.FilteredTracks.Where(x => x.FilePath == filePath)) t.IsPlaying = isPlaying;
            if (_queuePageInstance != null) foreach (Track t in _queuePageInstance.DisplayedTracks.Where(x => x.FilePath == filePath)) t.IsPlaying = isPlaying;
            if (_playlistsPageInstance != null) foreach (Track t in _playlistsPageInstance.DisplayedTracks.Where(x => x.FilePath == filePath)) t.IsPlaying = isPlaying;
        }
        catch { }   // purement visuel
    }

    /// <summary>Les pages ouvertes qui recalculent IsPlaying depuis App.NowPlayingFilePath (detail de playlist, albums...) : meme appels que PlayTrack.</summary>
    private void NotifyPagesNowPlaying()
    {
        try
        {
            string? id = App.NowPlayingId, path = App.NowPlayingFilePath;
            _libraryPageInstance?.SetNowPlayingId(id, path);
            switch (((ContentControl)ContentFrame).Content)
            {
                case Resona.Views.PlaylistDetailPage pdp: pdp.SetNowPlayingId(id, path); break;
                case Resona.Views.PlaylistsPage pp: pp.SetNowPlayingId(id, path); break;
                case Resona.Views.QueuePage qp: qp.SetNowPlayingId(id, path); break;
                case Resona.Views.AlbumsPage ap: ap.SetNowPlayingId(id, path); break;
                case Resona.Views.ArtistsPage arp: arp.SetNowPlayingId(id, path); break;
                case Resona.Views.GenresPage gp: gp.SetNowPlayingId(id, path); break;
                case Resona.Views.FoldersPage fp: fp.SetNowPlayingId(id, path); break;
            }
        }
        catch { }
    }

    /// <summary>Affiche enfin le son de l'ami (pochette arrivee, ou delai d'attente ecoule).</summary>
    private void FlushTogetherPending(string uid)
    {
        if (!_togetherActive || _togetherPendingUid != uid) return;
        _togetherPendingUid = null;
        var svc = ListenService.Instance;
        var cur = svc.Current;
        if (cur == null || cur.Uid != uid) return;
        ApplyNowPlayingUi(TogetherTrackFor(cur), playing: !svc.IsPaused);
        SetTogetherPlayIcon(!svc.IsPaused);
    }

    /// <summary>La pochette d'un son de l'ami vient d'arriver : on l'applique a son Track de remplacement et, s'il est affiche, au lecteur.</summary>
    private void OnTogetherCover(string uid, string path)
    {
        if (!_togetherActive) return;
        if (_togetherPreviewTracks.TryGetValue(uid, out var preview)) preview.CoverArtPath = path;   // pochette d'un son "a venir" de l'ami (Up next)
        if (!_togetherTracks.TryGetValue(uid, out var t)) return;   // pas encore affiche : TogetherQueueTrack la prendra a la creation
        t.CoverArtPath = path;
        if (ListenService.Instance.Current?.Uid == uid) UpdateDiscordTogether(force: true);   // la pochette de l'ami est arrivee : Discord la reprend
        if (_togetherPendingUid == uid) { FlushTogetherPending(uid); return; }   // affichage en attente de cette pochette : tout d'un coup, avec la bonne cover
        if (_togetherShownUid == uid && ReferenceEquals(_nowPlayingTrack, t))
        {
            SetPlayerCover(path);
            UpdateMiniPlayerUI(t);
            UpdatePlayerBarColorAsync(t);
        }
    }

    /// <summary>Track affichable d'un element de la file : toujours un objet dedie (Id = "tg:" + uid) pour que glisser / supprimer / jouer visent le bon element.</summary>
    private Track TogetherQueueTrack(QueueItem it)
    {
        if (!_togetherTracks.TryGetValue(it.Uid, out var t))
        {
            t = new Track
            {
                Id = TogetherIdPrefix + it.Uid,
                Title = it.Title,
                Artist = it.Artist,
                Album = it.Album,
                Duration = TimeSpan.FromMilliseconds(it.DurMs)
            };
            if (ListenService.Instance.TryGetLocalTrack(it.Uid, out var local) && local != null)
            {
                t.FilePath = local.FilePath;
                t.CoverArtPath = local.CoverArtPath;
                t.Year = local.Year;
            }
            else if (ListenService.Instance.TryGetCoverPath(it.Uid, out var received))
            {
                t.CoverArtPath = received;      // pochette de l'ami, deja arrivee
            }
            _togetherTracks[it.Uid] = t;
        }
        return t;
    }

    /// <summary>Track a afficher dans le lecteur : mon propre son = mon vrai Track (pochette, favori...), sinon le Track de remplacement.</summary>
    private Track TogetherTrackFor(QueueItem it)
    {
        if (ListenService.Instance.TryGetLocalTrack(it.Uid, out var local) && local != null) return local;
        return TogetherQueueTrack(it);
    }

    /// <summary>Recopie la file commune dans _manualQueue (page File d'attente + Up next).</summary>
    private void SyncTogetherQueue(bool force)
    {
        var list = ListenService.Instance.SnapshotQueue().Select(TogetherQueueTrack).ToList();
        if (!force && _manualQueue.SequenceEqual(list)) return;
        _manualQueue.Clear();
        _manualQueue.AddRange(list);
        _queuePageInstance?.SetQueue(_manualQueue);
        UpdateUpNextPanel();
    }

    /// <summary>Affiche un son dans le lecteur (textes, pochette, couleurs, grosse cover, mini lecteur, duree) sans toucher au moteur audio.</summary>
    private void ApplyNowPlayingUi(Track track, bool playing)
    {
        _nowPlayingId = track.Id;
        _nowPlayingTrack = track;
        _nowPlayingFilePath = track.FilePath;
        App.NowPlayingId = track.Id;
        App.NowPlayingFilePath = string.IsNullOrEmpty(track.FilePath) ? null : track.FilePath;
		_currentIndex = _library.FindIndex(t => t.Id == track.Id);   // comme PlayTrack : -1 pour un son de l'ami (les paroles, decalages... s'appuient dessus)

        SetNowPlayingTextAnimated(track);
        UpdateMiniPlayerUI(track);
        // Comme PlayTrack : la barre du lecteur est affichee AVANT de poser la pochette. Sinon (premier son recu, barre encore cachee) la
        // pochette est posee sans animation sur un element invisible, sa texture n'est pas prete quand la barre finit d'apparaitre et la
        // zone reste vide une image. (Pas en mini lecteur : la barre normale est masquee, elle reapparait a la sortie du mini.)
		if (!_isMiniPlayerMode) ShowPlayerBar();
        if (!string.IsNullOrEmpty(track.CoverArtPath)) SetPlayerCover(track.CoverArtPath);
        else ClearPlayerCover();
        UpdatePlayerBarColorAsync(track);
        TryEarlyNowPlayingUpdate(track, false);

        double dur = Math.Max(track.Duration.TotalSeconds, 1.0);
        ((RangeBase)ProgressSlider).Maximum = dur;
        ((RangeBase)ProgressSlider).Value = 0.0;
        if (MiniProgressSlider != null)
        {
            ((RangeBase)MiniProgressSlider).Maximum = dur;
            ((RangeBase)MiniProgressSlider).Value = 0.0;
        }
        TotalTimeText.Text = FormatTime(track.Duration);
        if (MiniTotalTimeText != null) MiniTotalTimeText.Text = FormatTime(track.Duration);
        CurrentTimeText.Text = "0:00";
        if (MiniCurrentTimeText != null) MiniCurrentTimeText.Text = "0:00";
        UpdateMiniPlayerUI(track);   // (re)pose les infos / la pochette du mini lecteur s'il est ouvert
        if (!_isMiniPlayerMode) ShowPlayerBar();
        SetTogetherPlayIcon(playing);
         UpdateUpNextPanel();
		TogetherLoadLyrics(track);
	}

	/// <summary>Paroles du son partage (les memes etapes que PlayTrack : choisies a la main, en cache, locales, puis recherche en ligne). Un son de l'ami n'a pas de fichier ici : recherche en ligne seulement.</summary>
	private void TogetherLoadLyrics(Track track)
	{
		_lrcLines.Clear();
		_lrcCurrentIndex = -1;
		UpdateLyricsOverlayTrackInfo(track);
		if (!App.Settings.Current.LyricsEnabled) return;
		bool hasFile = !string.IsNullOrEmpty(track.FilePath);
		bool persist = hasFile && !track.IsExternal;
		if (Resona.Services.LyricsOverrideService.TryGet(LyricsKey(track), out var picked))   // paroles choisies a la main (aussi pour un son de l'ami : cle = son identifiant de session)
		{
			track.Lyrics = picked.Lyrics;
			track.LyricsSynced = picked.Synced;
			LoadLyricsAsync(track.Lyrics, track.LyricsSynced);
		}
		else if (!string.IsNullOrEmpty(track.Lyrics))
		{
			string cleaned = App.Lyrics.SanitizeLyricsText(track.Lyrics, track.Artist, track.Title);
			bool ok = Resona.Services.LyricsService.IsPlausibleForTrack(cleaned, track.LyricsSynced, track.Duration);
			if (ok) { track.Lyrics = cleaned; LoadLyricsAsync(track.Lyrics, track.LyricsSynced); }
			else
			{
				track.Lyrics = null;
				track.LyricsSynced = false;
				if (persist) { _ = App.Cache.UpdateTrackAsync(track); }
				_ = FindMissingLyricsAsync(track);
			}
		}
		else _ = FindMissingLyricsAsync(track);
	}

    private void SetTogetherPlayIcon(bool playing)
    {
        if (_togetherActive) _togetherLastPlaying = playing;
        string glyph = playing ? "\ue769" : "\ue768";
        var margin = playing ? new Thickness(0.0) : new Thickness(2.0, 0.0, 0.0, 0.0);
        PlayPauseIcon.Glyph = glyph;
        ((FrameworkElement)PlayPauseIcon).Margin = margin;
        if (MiniPlayPauseIcon != null)
        {
            MiniPlayPauseIcon.Glyph = glyph;
            ((FrameworkElement)MiniPlayPauseIcon).Margin = margin;
        }
        UpdateTaskbarPlayPauseIcon(playing);
    }

    /// <summary>Appele par le minuteur du lecteur : la barre de progression suit la position partagee.</summary>
    private void TickTogether()
    {
        UpdateDiscordTogether(force: false);   // barre Discord : suit les deplacements dans la barre de lecture
        var svc = ListenService.Instance;
        var cur = svc.Current;
        if (_togetherReplaySeekSec >= 0.0)
        {
            if (cur != null && Environment.TickCount64 <= _togetherReplaySeekUntil)
            {
                double replayTarget = _togetherReplaySeekSec;
                _togetherReplaySeekSec = -1.0;
                BeginTogetherSeekHold(replayTarget);
                svc.Seek(TimeSpan.FromSeconds(replayTarget));
            }
            else if (Environment.TickCount64 > _togetherReplaySeekUntil) _togetherReplaySeekSec = -1.0;
        }
        if (cur == null || _isSliderDragging || _togetherPendingUid != null) return;
        double dur = Math.Max(1.0, cur.DurMs / 1000.0);
        double pos = Math.Min(dur, svc.PositionMs / 1000.0);
        if (_togetherSeekTick != 0 && !svc.IsStreamingMine)
        {
            // C'est l'ami qui diffuse : le curseur reste sur le point vise jusqu'a ce qu'il confirme le deplacement, puis suit le son reel.
            // (Le faire avancer des le clic le mettait en avance sur le son, d'ou un petit retour en arriere ensuite.)
            var ack = svc.RemoteSeekAck;
            bool done = ack.Count != _togetherSeekAckCount && Math.Abs(ack.TargetMs - _togetherSeekTargetSec * 1000.0) < 50.0;
            if (done || Environment.TickCount64 - _togetherSeekTick > 3000)
            {
                _togetherSeekTick = 0;
                pos = Math.Min(dur, svc.PositionMs / 1000.0);
            }
            else pos = Math.Min(dur, _togetherSeekTargetSec);
        }
        else if (_togetherSeekTick != 0)
        {
            // Juste apres un deplacement manuel, la position partagee met un instant a suivre (elle montre l'ancienne) : on garde la position visee
            // (qui avance seule) tant que le service n'a pas rattrape, pour que le curseur ne fasse pas d'aller-retour.
            long el = Environment.TickCount64 - _togetherSeekTick;
            double expected = _togetherSeekTargetSec + (svc.IsPaused ? 0.0 : el / 1000.0);
            double tol = Math.Max(1.5, svc.Settings.DelayMs / 1000.0 + 0.7);
            if (el > 3000 || Math.Abs(pos - expected) <= tol) _togetherSeekTick = 0;
            else pos = Math.Min(dur, expected);
        }
        var slider = (RangeBase)ProgressSlider;
        if (Math.Abs(slider.Maximum - dur) > 0.01)
        {
            slider.Maximum = dur;
            if (MiniProgressSlider != null) ((RangeBase)MiniProgressSlider).Maximum = dur;
            TotalTimeText.Text = FormatTime(TimeSpan.FromSeconds(dur));
            if (MiniTotalTimeText != null) MiniTotalTimeText.Text = TotalTimeText.Text;
        }
        if (Math.Abs(slider.Value - pos) > 0.05)
        {
            slider.Value = pos;
            if (MiniProgressSlider != null) ((RangeBase)MiniProgressSlider).Value = pos;
        }
        string text = FormatTime(TimeSpan.FromSeconds(pos));
        if (CurrentTimeText.Text != text)
        {
        CurrentTimeText.Text = text;
        if (MiniCurrentTimeText != null) MiniCurrentTimeText.Text = text;
        }
		TickSyncedLyrics(TimeSpan.FromSeconds(pos));   // paroles synchronisees : suivent la position partagee
    }

    // ---- Commandes du lecteur (redirigees depuis les boutons habituels) ----------------------------------------------------

    private void TogetherTogglePause()
    {
        var svc = ListenService.Instance;
        if (svc.Current == null)
        {
            // Lecture simple : apres la fin du son plus rien ne joue ; Lecture rejoue alors le son qui vient de finir (au lieu de passer au suivant).
            if (_playbackMode == PlaybackMode.Off && svc.SnapshotQueue().Count == 0 && svc.CanSkipBack && svc.SkipBack()) return;
            _togetherManualAdvanceUntil = Environment.TickCount64 + 3000;
            svc.AdvanceIfIdle();   // rien ne joue : on relance (file commune, sinon mes sons)
            return;
        }
        svc.TogglePause(!svc.IsPaused);
    }

    private double _togetherReplaySeekSec = -1.0;   // position cliquee pour rejouer le son fini : appliquee des que le son rejoue
    private long _togetherReplaySeekUntil;

    /// <summary>
    /// Lecture simple, le son est fini (plus rien ne joue) et on clique sur la barre : le dernier son de la session rejoue, puis on se place a l'endroit clique.
    /// </summary>
    private void TogetherReplayLastAt(double targetSec)
    {
        var svc = ListenService.Instance;
        if (_playbackMode != PlaybackMode.Off || svc.SnapshotQueue().Count != 0 || !svc.CanSkipBack) return;
        _togetherReplaySeekSec = Math.Max(0.0, targetSec);
        _togetherReplaySeekUntil = Environment.TickCount64 + 5000;
        if (!svc.SkipBack()) _togetherReplaySeekSec = -1.0;
    }

    private void TogetherNext()
    {
        _togetherManualAdvanceUntil = Environment.TickCount64 + 3000;   // Suivant passe au son suivant meme en lecture simple
        ListenService.Instance.SkipCurrent();
    }

    private void TogetherPrev()
    {
        // "Precedent" = le son d'avant dans l'historique commun de la session (joue par l'un ou l'autre) ; sans historique, retour au debut du son en cours.
        var svc = ListenService.Instance;
        if (svc.SkipBack()) return;
        if (svc.Current != null) { BeginTogetherSeekHold(0.0); svc.Seek(TimeSpan.Zero); }
    }

    private void BeginTogetherSeekHold(double targetSec)
    {
        _togetherSeekTargetSec = Math.Max(0.0, targetSec);
        _togetherSeekAckCount = ListenService.Instance.RemoteSeekAck.Count;
        _togetherSeekTick = Math.Max(1L, Environment.TickCount64);
    }

    private void TogetherSeekToSlider()
    {
        if (ListenService.Instance.Current == null) { TogetherReplayLastAt(((RangeBase)ProgressSlider).Value); return; }   // son fini : un clic sur la barre le rejoue
        double target = ((RangeBase)ProgressSlider).Value;
        BeginTogetherSeekHold(target);
        ListenService.Instance.Seek(TimeSpan.FromSeconds(target));
    }

    private void TogetherSeekRelative(double seconds)
    {
        var svc = ListenService.Instance;
        var cur = svc.Current;
        if (cur == null) return;
        double target = Math.Clamp(svc.PositionMs / 1000.0 + seconds, 0.0, Math.Max(0.0, cur.DurMs / 1000.0 - 0.5));
        BeginTogetherSeekHold(target);
        svc.Seek(TimeSpan.FromSeconds(target));
    }

    // ---- Lecture d'un son local (PlayTrack redirige ici) -------------------------------------------------------------------

    /// <summary>Appele par PlayTrack en mode Together : le son est diffuse depuis MON PC (ou, pour un element de la file, par son proprietaire).</summary>
    private void TogetherPlayFromPlayTrack(Track track)
    {
        var svc = ListenService.Instance;
        if (track.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal)) { svc.PlayQueueItemNow(track.Id.Substring(TogetherIdPrefix.Length)); return; }
        if (string.IsNullOrEmpty(track.FilePath) || !File.Exists(track.FilePath)) return;
        svc.PlayOwnNow(track, manual: !_togetherAutoAdvance);
    }

    /// <summary>La file commune est vide et c'est moi qui enchaine : meme logique que le bouton Suivant, avec MES sons et MES reglages (aleatoire, repetition...).</summary>
    private long _togetherManualAdvanceUntil;   // Environment.TickCount64 : jusqu'a quand un enchainement vient d'un clic (Suivant / Lecture), pas de la fin naturelle d'un son

    private void TogetherAutoAdvance()
    {
        if (!_togetherActive) return;
        bool manualKick = Environment.TickCount64 < _togetherManualAdvanceUntil;
        if (_queue == null || _queue.Count == 0)
        {
            // Rien n'a jamais ete lance de mon cote (aucune liste de lecture) : avec l'alternance je pars quand meme de ma bibliotheque (son au hasard),
            // sinon l'ami enchainerait tout seul avec ses sons. Lecture simple : on s'arrete comme d'habitude, sauf clic sur Suivant / Lecture.
            if (ListenService.Instance.AlternateMix && (_playbackMode != PlaybackMode.Off || manualKick) && _library != null && _library.Count > 0)
            {
                Track? seed = _togetherSeedList?.FirstOrDefault(t => !string.IsNullOrEmpty(t.FilePath) && File.Exists(t.FilePath));
                for (int i = 0; i < 40 && seed == null; i++)
                {
                    var candidate = _library[Random.Shared.Next(_library.Count)];
                    if (!string.IsNullOrEmpty(candidate.FilePath) && File.Exists(candidate.FilePath)) seed = candidate;
                }
                if (seed != null)
                {
                    _togetherAutoAdvance = true;
                    try { PlayTrack(seed, _togetherSeedList != null && _togetherSeedList.Contains(seed) ? _togetherSeedList : _library, isGoingBack: false, isGoingForward: false); }
                    finally { _togetherAutoAdvance = false; }
                    return;
                }
            }
            ListenService.Instance.PassFallbackToPeer();   // vraiment rien a lancer : avec l'alternance, l'ami enchaine
            return;
        }   // pas de liste en cours : avec l'alternance, l'ami enchaine
        Track? next = null;
        bool forward = false;
        switch (_playbackMode)
        {
            case PlaybackMode.RepeatOne:
                if (_queueIndex >= 0 && _queueIndex < _queue.Count) next = _queue[_queueIndex];
                break;
            case PlaybackMode.Shuffle:
                next = _playbackFuture.Count > 0 ? _playbackFuture.Pop() : PickRandomTrack();
                forward = true;
                break;
            case PlaybackMode.Off:
                // Lecture simple : le son se termine puis la lecture s'arrete (comme hors session), meme avec l'alternance (qui ne decide que de QUI enchaine,
                // pas de SI on enchaine). Seul un clic sur Suivant / Lecture passe quand meme au son suivant.
                if (manualKick && _queueIndex >= 0 && _queueIndex < _queue.Count - 1) next = _queue[_queueIndex + 1];
                break;
            default:
                if (_queueIndex >= 0 && _queueIndex < _queue.Count - 1) next = _queue[_queueIndex + 1];
                else if (_playbackMode == PlaybackMode.RepeatAll) next = _queue[0];
                break;
        }
        if (next == null) { ListenService.Instance.PassFallbackToPeer(); return; }   // fin de liste : avec l'alternance, l'ami enchaine
        _togetherAutoAdvance = true;
        try { PlayTrack(next, _queue, isGoingBack: false, isGoingForward: forward); }
        finally { _togetherAutoAdvance = false; }
    }

    // ---- File d'attente commune ----------------------------------------------------------------------------------------------

    private void TogetherAdd(Track track) => ListenService.Instance.AddOwnTrack(track);

    private void TogetherRemove(Track track)
    {
        if (track.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal))
        {
            ListenService.Instance.RemoveItem(track.Id.Substring(TogetherIdPrefix.Length));   // file commune
            return;
        }
        if (track.Id.StartsWith(TogetherPreviewPrefix, StringComparison.Ordinal)) return;   // suite de l'ami : elle est sur son PC, je n'y touche pas

        // Un de MES sons de la suite : retire de ma propre liste de lecture (puis la suite est re-annoncee a l'ami).
        if (_playbackMode == PlaybackMode.Shuffle)
        {
            _shuffleUpcoming.Remove(track);
            if (_playbackFuture != null && _playbackFuture.Contains(track))
            {
                var keep = _playbackFuture.Where(t => !ReferenceEquals(t, track)).Reverse().ToList();   // Stack : l'enumeration part du sommet
                _playbackFuture.Clear();
                foreach (var t in keep) _playbackFuture.Push(t);
            }
        }
        else if (_queue != null && _playbackMode != PlaybackMode.RepeatOne)
        {
            int idx = _queue.IndexOf(track);
            if (idx >= 0 && idx != _queueIndex)
            {
                _queue.RemoveAt(idx);
                if (idx < _queueIndex) _queueIndex--;
            }
        }
        ApplyTogetherUpNext();
    }

    private void TogetherReorder(List<Track> ordered)
    {
        // 1) File commune : l'ordre des sons "tg:" est envoye a l'ami.
        ListenService.Instance.ReorderQueue(ordered.Where(t => t.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal)).Select(t => t.Id.Substring(TogetherIdPrefix.Length)));

        // 2) Ma propre suite : l'ordre de mes sons est applique a la fin de ma liste de lecture (ordre normal) ou a l'aleatoire a venir.
        var mine = ordered.Where(t => !t.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal) && !t.Id.StartsWith(TogetherPreviewPrefix, StringComparison.Ordinal)).ToList();
        if (mine.Count > 1 && _queue != null)
        {
            if (_playbackMode == PlaybackMode.Shuffle)
            {
                var inFuture = _playbackFuture != null ? new HashSet<Track>(_playbackFuture) : new HashSet<Track>();
                var shuffled = mine.Where(t => !inFuture.Contains(t)).ToList();
                var rest = _shuffleUpcoming.Where(t => !shuffled.Contains(t)).ToList();
                _shuffleUpcoming.Clear();
                _shuffleUpcoming.AddRange(shuffled);
                _shuffleUpcoming.AddRange(rest);
            }
            else if (_playbackMode != PlaybackMode.RepeatOne && _queueIndex >= 0 && _queueIndex < _queue.Count)
            {
                var tail = _queue.Skip(_queueIndex + 1).ToList();
                var tailSet = new HashSet<Track>(tail);
                var reordered = mine.Where(t => tailSet.Contains(t)).ToList();
                var rest = tail.Where(t => !reordered.Contains(t)).ToList();   // au-dela des 50 affiches
                var head = _queue.Take(_queueIndex + 1).ToList();
                _queue.Clear();
                _queue.AddRange(head);
                _queue.AddRange(reordered);
                _queue.AddRange(rest);
            }
        }
        // Reconstruit le panneau (ordre reel) et re-annonce ma suite, une fois le glisser-deposer termine.
        DispatcherQueue.TryEnqueue(() => { try { ApplyTogetherUpNext(); } catch { } });
    }

    private void TogetherPlayQueueItem(Track track)
    {
        if (track.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal))
            ListenService.Instance.PlayQueueItemNow(track.Id.Substring(TogetherIdPrefix.Length));
    }

    /// <summary>Clic / double-clic sur un son de la page File d'attente : en session il passe tout de suite dans la file commune, sinon comportement habituel.</summary>
    public void PlayManualQueueTrack(Track track)
    {
        if (_togetherActive) { TogetherPlayQueueItem(track); return; }
        RemoveFromQueue(track);
        PlayTrack(track, null, false, false, null, true);
    }

    /// <summary>
    /// Up next en session : 1) la file commune (toujours en premier), 2) la suite de celui qui enchaine ensuite (le dernier a avoir lance un son) :
    /// ma propre suite si c'est moi (meme calcul que l'enchainement automatique), sinon la suite annoncee par l'ami.
    /// </summary>
    private void ApplyTogetherUpNext()
    {
        PublishTogetherUpcoming();   // meme panneau ferme : l'ami peut avoir le sien ouvert
        if (!_isUpNextPanelOpen || UpNextPanel == null) return;
        UpNextHeader.Text = Strings.Current.MainWindow_UpNext_Header + " · Together";
        if (UpNextListView.ItemsSource == null) UpNextListView.ItemsSource = _upNextObsList;

        var svc = ListenService.Instance;
        var list = new List<Track>(_manualQueue);
        if (svc.AlternateMix)
        {
            // Alternance : apres la file commune, un son de chacun, a tour de role (dans l'ordre des participants, en commencant par celui qui lance le prochain son).
            var lists = new List<List<Track>>();
            var keepAlt = new HashSet<string>();
            foreach (string memberId in svc.AlternationOrder())
            {
                if (memberId == svc.Settings.SelfId) { lists.Add(TogetherFollowOnTracks(50)); continue; }
                var memberItems = svc.SnapshotUpcomingOf(memberId);
                foreach (var mi in memberItems) keepAlt.Add(mi.Uid);
                lists.Add(memberItems.Select(TogetherPreviewTrack).ToList());
            }
            int limit = list.Count + 60;
            int rows = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
            for (int i = 0; i < rows && list.Count < limit; i++)
                foreach (var l in lists)
                    if (i < l.Count && list.Count < limit) list.Add(l[i]);
            foreach (string stale in _togetherPreviewTracks.Keys.Where(key => !keepAlt.Contains(key)).ToList()) _togetherPreviewTracks.Remove(stale);
        }
        else if (svc.IsDriverMe) list.AddRange(TogetherFollowOnTracks(50));
        else
        {
            var items = svc.SnapshotUpcomingOf(svc.EffectiveDriverId);
            foreach (var it in items) list.Add(TogetherPreviewTrack(it));
            var keep = new HashSet<string>(items.Select(i => i.Uid));
            foreach (string stale in _togetherPreviewTracks.Keys.Where(key => !keep.Contains(key)).ToList()) _togetherPreviewTracks.Remove(stale);
        }
        if (_upNextObsList.SequenceEqual(list)) return;
        _upNextObsList.Clear();
        foreach (Track t in list) _upNextObsList.Add(t);
    }

    /// <summary>La suite de MES sons telle que TogetherAutoAdvance l'enchainera (repetition d'un son, repetition de la liste, aleatoire, ordre normal).</summary>
    private List<Track> TogetherFollowOnTracks(int max)
    {
        var list = new List<Track>();
        if (_queue == null || _queue.Count == 0)
        {
            if (_togetherSeedList != null) list.AddRange(_togetherSeedList.Take(max));   // aucune liste lancee : la liste tiree au hasard a l'arrivee
            return list;
        }
        switch (_playbackMode)
        {
            case PlaybackMode.RepeatOne:
                if (_queueIndex >= 0 && _queueIndex < _queue.Count) list.Add(_queue[_queueIndex]);
                break;
            case PlaybackMode.Shuffle:
                if (_playbackFuture != null) list.AddRange(_playbackFuture);
                if (_shuffleUpcoming.Count == 0 && _queue.Count > 1) RegenerateShuffleUpcoming();
                list.AddRange(_shuffleUpcoming);
                break;
            default:
                if (_queueIndex >= 0 && _queueIndex < _queue.Count - 1) list.AddRange(_queue.Skip(_queueIndex + 1));
                if (_playbackMode == PlaybackMode.RepeatAll && _queueIndex >= 0) list.AddRange(_queue.Take(_queueIndex + 1));
                break;
        }
        return list.Take(max).ToList();
    }

    /// <summary>Si c'est moi qui enchaine, j'annonce a l'ami la suite de mes sons (il n'a pas mes fichiers) pour son Up next. Ne renvoie rien si elle n'a pas change.</summary>
    private void PublishTogetherUpcoming()
    {
        var svc = ListenService.Instance;
        if (!_togetherActive || !svc.IsConnected || (!svc.IsDriverMe && !svc.AlternateMix)) return;   // avec l'alternance, chacun annonce sa suite
        var tracks = TogetherFollowOnTracks(30);
        // Uid stable par son (hash sale avec mon identifiant : pas de chemin de fichier envoye) : la meme pochette n'est envoyee qu'une fois pour toute la session.
        var items = tracks.Select(t => new QueueItem
        {
            Uid = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(svc.Settings.SelfId + "|" + (string.IsNullOrEmpty(t.FilePath) ? t.Id : t.FilePath)))).ToLowerInvariant(),
            OwnerId = svc.Settings.SelfId,
            Title = t.Title ?? "",
            Artist = t.Artist ?? "",
            Album = t.Album ?? "",
            DurMs = (int)t.Duration.TotalMilliseconds
        }).ToList();
        svc.PublishUpcoming(items, tracks.Select(t => t.CoverArtPath).ToList());
    }

    private Track TogetherPreviewTrack(QueueItem it)
    {
        if (!_togetherPreviewTracks.TryGetValue(it.Uid, out var t))
        {
            t = new Track
            {
                Id = TogetherPreviewPrefix + it.Uid,
                Title = it.Title,
                Artist = it.Artist,
                Album = it.Album,
                Duration = TimeSpan.FromMilliseconds(it.DurMs)
            };
            if (ListenService.Instance.TryGetCoverPath(it.Uid, out var cover)) t.CoverArtPath = cover;   // pochette deja arrivee
            _togetherPreviewTracks[it.Uid] = t;
        }
        return t;
    }

    /// <summary>Clic sur un son d'Up next en session : element de la file commune = jouer maintenant ; un de mes sons a venir = le lancer ; son a venir de l'ami = rien (il est sur son PC).</summary>
    private void TogetherUpNextClick(Track track)
    {
        if (track.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal)) { TogetherPlayQueueItem(track); return; }
        if (track.Id.StartsWith(TogetherPreviewPrefix, StringComparison.Ordinal)) return;
        PlayTrack(track, _queue);
    }

    // ---- Reactions -------------------------------------------------------------------------------------------------------------

    private static readonly string[] TogetherReactions = { "❤️", "🔥", "😂", "👏", "😮", "🎧" };

    // ---- Notification dans l'app (visible partout) ---------------------------------------------------------------------------

    private Border? _appToast;

    /// <summary>En session : j'ai change le mode de lecture, l'ami prend le meme.</summary>
    private void TogetherBroadcastPlaybackMode()
    {
        if (_togetherActive) ListenService.Instance.SendRepeatMode((int)_playbackMode);
    }

    /// <summary>L'ami a change le mode de lecture (ou, a la connexion, celui de la personne qui invite s'impose) : meme effet que mon propre choix, sans le renvoyer.</summary>
    private void ApplyRemotePlaybackMode(int value)
    {
        var mode = (PlaybackMode)Math.Clamp(value, 0, 3);
        if (_playbackMode == mode) return;
        _playbackMode = mode;
        if (mode == PlaybackMode.Shuffle) RegenerateShuffleUpcoming();
        App.Settings.Current.SavedPlaybackMode = (int)mode;
        App.Settings.SaveAsync();
        UpdateRepeatButtonVisual();
        UpdatePlayerButtonsColor();
        UpdateUpNextPanel();
    }

    // ---- Bulle d'invitation / demande d'ami (Accepter / Refuser) + pastille "non vue" sur l'entree À deux ---------------------

    private readonly HashSet<string> _listenUnseen = new();   // demandes / invitations dont la bulle est passee sans reponse (cle "r:id" / "i:id")
    private Border? _incomingToast;
    private string? _incomingToastKey;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _incomingTimer;

    private static string IncomingKey(IncomingView v) => (v.IsInvite ? "i:" : "r:") + v.Id;

    private bool IsListenPageVisible() => ((ContentControl)ContentFrame).Content is Resona.Views.ListenPage && ((UIElement)ContentFrame).Visibility == Visibility.Visible;

    /// <summary>On vient d'ouvrir la page À deux : la pastille s'efface.</summary>
    private void ClearListenUnseen() { CloseIncomingToast(markUnseen: false); _listenUnseen.Clear(); UpdateListenBadge(); }

    /// <summary>
    /// Bulle "Accepter / Refuser" a l'arrivee d'une invitation ou d'une demande d'ami (n'importe quelle page, sauf la page À deux qui la montre deja).
    /// Sans reponse a la fin de la bulle, une pastille reste sur l'entree À deux du menu jusqu'a l'ouverture de la page.
    /// </summary>
    private void ShowIncomingToast(IncomingView inc)
    {
        if (IsListenPageVisible()) return;
        CloseIncomingToast(markUnseen: true);   // une bulle encore ouverte sans reponse passe en pastille
        if (_appToast != null) { ((Panel)RootGrid).Children.Remove(_appToast); _appToast = null; }

        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var panel = new StackPanel { Spacing = 8 };
        var texts = new StackPanel { Spacing = 2 };
        texts.Children.Add(new TextBlock { Text = inc.Name, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock
        {
            Text = inc.IsInvite ? TG("t'invite à écouter ensemble 🎧", "invites you to listen together 🎧") : TG("veut t'ajouter en ami.", "wants to add you as a friend."),
            FontSize = 13, Foreground = white, Opacity = 0.85, TextWrapping = TextWrapping.Wrap, MaxLines = 3
        });
        panel.Children.Add(texts);

        var accept = new Button { Content = TG("Accepter", "Accept"), MinWidth = 96 };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent) && accent is Style accentStyle) accept.Style = accentStyle;
        var decline = new Button { Content = TG("Refuser", "Decline"), MinWidth = 96 };
        accept.Click += async (s, e) =>
        {
            CloseIncomingToast(markUnseen: false);
            if (!inc.IsInvite) { FriendsService.Instance.AcceptRequest(inc.Id); return; }
            string? err = await FriendsService.Instance.AcceptInviteAsync(inc.Id);
            if (err != null) ShowAppToast(inc.Name, err);
        };
        decline.Click += (s, e) =>
        {
            CloseIncomingToast(markUnseen: false);
            if (inc.IsInvite) FriendsService.Instance.DeclineInvite(inc.Id); else FriendsService.Instance.DeclineRequest(inc.Id);
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(decline);
        buttons.Children.Add(accept);
        panel.Children.Add(buttons);

        var move = new TranslateTransform { X = 40 };
        var toast = new Border
        {
            MinWidth = 260,
            MaxWidth = 360,
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, _dlPromptToast != null ? 214 : 52, 18, 0),
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xF0, 0x1C, 0x1C, 0x24)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Child = panel,
            RenderTransform = move,
            Opacity = 0
        };
        Canvas.SetZIndex(toast, 2002);
        Grid.SetRowSpan(toast, 3);
        ((Panel)RootGrid).Children.Add(toast);
        _incomingToast = toast;
        _incomingToastKey = IncomingKey(inc);

        var slide = new DoubleAnimation { From = 40, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(380)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(slide, move);
        Storyboard.SetTargetProperty(slide, "X");
        var fadeIn = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(220)) };
        Storyboard.SetTarget(fadeIn, toast);
        Storyboard.SetTargetProperty(fadeIn, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(slide);
        sb.Children.Add(fadeIn);
        sb.Begin();

        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(12);
        timer.IsRepeating = false;
        timer.Tick += (s, e) => { timer.Stop(); if (ReferenceEquals(_incomingToast, toast)) CloseIncomingToast(markUnseen: true); };
        _incomingTimer = timer;
        timer.Start();
    }

    private void CloseIncomingToast(bool markUnseen)
    {
        _incomingTimer?.Stop();
        _incomingTimer = null;
        var toast = _incomingToast;
        string? key = _incomingToastKey;
        _incomingToast = null;
        _incomingToastKey = null;
        if (toast == null) return;
        if (markUnseen && key != null) { _listenUnseen.Add(key); UpdateListenBadge(); }
        var fade = new DoubleAnimation { To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(220)) };
        Storyboard.SetTarget(fade, toast);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(fade);
        sb.Completed += (s, a) => ((Panel)RootGrid).Children.Remove(toast);
        sb.Begin();
    }

    /// <summary>Pastille (nombre) sur l'entree "À deux" du menu tant qu'il reste des demandes d'ami ou des invitations a traiter, quelle que soit la page.</summary>
    private void UpdateListenBadge()
    {
        try
        {
            var pending = new HashSet<string>(FriendsService.Instance.GetIncoming().Select(IncomingKey));
            _listenUnseen.RemoveWhere(k => !pending.Contains(k));   // deja traitee (page, annulee par l'ami...) : plus rien a signaler
            if (IsListenPageVisible()) _listenUnseen.Clear();
            int n = _listenUnseen.Count;
            ListenBadge.Value = n;
            ListenBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) { try { Resona.Services.LogService.Write("Listen", ex, "Pastille A deux"); } catch { } }
    }

    /// <summary>
    /// Petite bulle en haut a droite de la fenetre, quelle que soit la page : signe d'un ami, invitation, demande d'ami...
    /// (la page Ecoute a deux affiche deja sa propre banniere : on n'en double pas l'affichage). Disparait seule apres quelques secondes, ou au clic.
    /// </summary>
    private void ShowAppToast(string title, string text)
    {
        if (((ContentControl)ContentFrame).Content is Resona.Views.ListenPage && ((UIElement)ContentFrame).Visibility == Visibility.Visible) return;
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(text)) return;
        if (_appToast != null) { ((Panel)RootGrid).Children.Remove(_appToast); _appToast = null; }

        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var panel = new StackPanel { Spacing = 2 };
        if (!string.IsNullOrWhiteSpace(title))
            panel.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrWhiteSpace(text))
            panel.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = white, Opacity = 0.85, TextWrapping = TextWrapping.Wrap, MaxLines = 3 });

        var move = new TranslateTransform { X = 40 };
        var toast = new Border
        {
            MinWidth = 220,
            MaxWidth = 340,
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, _dlPromptToast != null ? 214 : 52, 18, 0),   // sous la bulle d'autorisation si elle est affichee
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xF0, 0x1C, 0x1C, 0x24)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Child = panel,
            RenderTransform = move,
            Opacity = 0
        };
        Canvas.SetZIndex(toast, 2000);
        Grid.SetRowSpan(toast, 3);
        toast.Tapped += (s, e) => DismissAppToast(toast);
        ((Panel)RootGrid).Children.Add(toast);
        _appToast = toast;

        var slide = new DoubleAnimation { From = 40, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(380)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(slide, move);
        Storyboard.SetTargetProperty(slide, "X");
        var fadeIn = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(220)) };
        Storyboard.SetTarget(fadeIn, toast);
        Storyboard.SetTargetProperty(fadeIn, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(slide);
        sb.Children.Add(fadeIn);
        sb.Begin();

        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(5500);
        timer.IsRepeating = false;
        timer.Tick += (s, e) => { timer.Stop(); DismissAppToast(toast); };
        timer.Start();
    }

    private void DismissAppToast(Border toast)
    {
        if (!ReferenceEquals(_appToast, toast)) return;   // deja remplacee ou fermee
        _appToast = null;
        var fade = new DoubleAnimation { To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(220)) };
        Storyboard.SetTarget(fade, toast);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(fade);
        sb.Completed += (s, a) => ((Panel)RootGrid).Children.Remove(toast);
        sb.Begin();
    }

    // ---- Demande de telechargement d'un de MES sons (bulle avec boutons) ------------------------------------------------------

    private Border? _dlPromptToast;
    private string? _dlPromptUid;

    /// <summary>
    /// Bulle "Autoriser / Refuser" : l'ami veut telecharger un de MES sons. Visible quelle que soit la page (y compris Ecoute a deux), elle reste
    /// affichee tant que je n'ai pas repondu ; le service la ferme seul au bout de 45 s (la demande est alors refusee) ou en fin de session.
    /// </summary>
    private void ShowDownloadRequestToast(string uid, string who, string label)
    {
        CloseDownloadRequestToast(null, immediate: true);
        if (_appToast != null) { ((Panel)RootGrid).Children.Remove(_appToast); _appToast = null; }   // meme emplacement : la demande passe avant

        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        var panel = new StackPanel { Spacing = 8 };
        var texts = new StackPanel { Spacing = 2 };
        texts.Children.Add(new TextBlock { Text = TG("Demande de téléchargement", "Download request"), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock
        {
            Text = TG(who + " veut télécharger « " + label + " ».", who + " wants to download \"" + label + "\"."),
            FontSize = 13, Foreground = white, Opacity = 0.85, TextWrapping = TextWrapping.Wrap, MaxLines = 3
        });
        panel.Children.Add(texts);

        var allow = new Button { Content = TG("Autoriser", "Allow"), MinWidth = 96 };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent) && accent is Style accentStyle) allow.Style = accentStyle;
        var deny = new Button { Content = TG("Refuser", "Decline"), MinWidth = 96 };
        allow.Click += (s, e) => AnswerDownloadRequest(uid, true);
        deny.Click += (s, e) => AnswerDownloadRequest(uid, false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(deny);
        buttons.Children.Add(allow);
        panel.Children.Add(buttons);

        var move = new TranslateTransform { X = 40 };
        var toast = new Border
        {
            MinWidth = 260,
            MaxWidth = 360,
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 52, 18, 0),
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xF0, 0x1C, 0x1C, 0x24)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Child = panel,
            RenderTransform = move,
            Opacity = 0
        };
        Canvas.SetZIndex(toast, 2001);
        Grid.SetRowSpan(toast, 3);
        ((Panel)RootGrid).Children.Add(toast);
        _dlPromptToast = toast;
        _dlPromptUid = uid;

        var slide = new DoubleAnimation { From = 40, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(380)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(slide, move);
        Storyboard.SetTargetProperty(slide, "X");
        var fadeIn = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(220)) };
        Storyboard.SetTarget(fadeIn, toast);
        Storyboard.SetTargetProperty(fadeIn, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(slide);
        sb.Children.Add(fadeIn);
        sb.Begin();
    }

    // ---- Progression du telechargement d'un son de l'ami (bulle en bas a droite) ------------------------------------------------

    private Border? _dlProgressToast;
    private TextBlock? _dlProgressTitle;
    private TextBlock? _dlProgressPct;
    private ProgressBar? _dlProgressBar;

    /// <summary>Bulle de progression : apparait quand l'ami a autorise et que les octets arrivent, se met a jour en continu, se ferme a la fin (ou en cas d'echec).</summary>
    private void UpdateDownloadProgressToast(string title, long done, long total)
    {
        if (total <= 0) return;
        double pct = Math.Clamp(done * 100.0 / total, 0, 100);
        if (_dlProgressToast == null)
        {
            var white = new SolidColorBrush(Microsoft.UI.Colors.White);
            _dlProgressTitle = new TextBlock { FontSize = 13, Foreground = white, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis };
            _dlProgressPct = new TextBlock { FontSize = 13, Foreground = white, HorizontalAlignment = HorizontalAlignment.Right };
            _dlProgressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var head = new TextBlock { Text = TG("Téléchargement", "Downloading"), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = white };
            Grid.SetColumn(_dlProgressPct, 1);
            header.Children.Add(head);
            header.Children.Add(_dlProgressPct);
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(header);
            panel.Children.Add(_dlProgressTitle);
            panel.Children.Add(_dlProgressBar);
            var toast = new Border
            {
                Width = 300,
                Padding = new Thickness(16, 12, 16, 14),
                Margin = new Thickness(0, 0, 18, 110),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xF0, 0x1C, 0x1C, 0x24)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = panel
            };
            Canvas.SetZIndex(toast, 2001);
            Grid.SetRowSpan(toast, 3);
            ((Panel)RootGrid).Children.Add(toast);
            _dlProgressToast = toast;
        }
        _dlProgressTitle!.Text = title;
        _dlProgressBar!.Value = pct;
        _dlProgressPct!.Text = (int)pct + " %";
    }

    private void CloseDownloadProgressToast()
    {
        var toast = _dlProgressToast;
        if (toast == null) return;
        _dlProgressToast = null;
        _dlProgressTitle = null; _dlProgressPct = null; _dlProgressBar = null;
        ((Panel)RootGrid).Children.Remove(toast);
    }

    private void AnswerDownloadRequest(string uid, bool allow)
    {
        ListenService.Instance.RespondFileRequest(uid, allow);
        CloseDownloadRequestToast(uid);
    }

    /// <summary>Ferme la bulle d'autorisation (uid = celle de cette demande ; null = quelle qu'elle soit).</summary>
    private void CloseDownloadRequestToast(string? uid, bool immediate = false)
    {
        var toast = _dlPromptToast;
        if (toast == null || (uid != null && uid != _dlPromptUid)) return;
        _dlPromptToast = null;
        _dlPromptUid = null;
        if (immediate) { ((Panel)RootGrid).Children.Remove(toast); return; }
        var fade = new DoubleAnimation { To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(220)) };
        Storyboard.SetTarget(fade, toast);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(fade);
        sb.Completed += (s, a) => ((Panel)RootGrid).Children.Remove(toast);
        sb.Begin();
    }

    /// <summary>Sous-menu "Reactions" du clic droit sur un son : uniquement en session et jamais en multi-selection (appele par BuildTrackMenu).</summary>
    private void AddTogetherReactionsMenu(MenuFlyout menu, Track track)
    {
        if (!_togetherActive) return;
        // Son de l'ami (Id "tg:"...) : on peut en telecharger le fichier dans son dossier de telechargement (avec ses metadonnees et sa pochette).
        if (track.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal))
        {
            var dl = new MenuFlyoutItem
            {
                Text = TG("Télécharger ce son", "Download this track"),
                Icon = new FontIcon { Glyph = "\ue896" }
            };
            dl.Click += (s, a) => StartTogetherDownload(track);
            menu.Items.Add(dl);
        }
        var sub = new MenuFlyoutSubItem
        {
            Text = TG("Réactions", "Reactions"),
            Icon = new FontIcon { Glyph = "\ue76e" }
        };
        foreach (string emoji in TogetherReactions)
        {
            string e = emoji;
            var item = new MenuFlyoutItem { Text = e };
            item.Click += (s, a) => SendTogetherReaction(e, track);
            sub.Items.Add(item);
        }
        menu.Items.Add(sub);
    }

    private void StartTogetherDownload(Track track)
    {
        if (!track.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal)) return;
        string? err = ListenService.Instance.RequestDownload(track.Id.Substring(TogetherIdPrefix.Length), string.IsNullOrWhiteSpace(track.Title) ? "?" : track.Title);
        if (err != null) ListenService.Instance.NotifyExternal(TG("Téléchargement", "Download"), err);
    }

    private void SendTogetherReaction(string emoji, Track track)
    {
        ListenService.Instance.SendReaction(emoji, track.Title);
        ShowTogetherReaction(TG("Toi", "You"), emoji, track.Title);
    }

    /// <summary>Bulle animee au-dessus du lecteur (ecran de l'ami : sa reaction ; ecran local : retour de la mienne).</summary>
    private void ShowTogetherReaction(string from, string emoji, string title)
    {
        var layer = TogetherReactionLayer;
        if (layer == null || string.IsNullOrEmpty(emoji)) return;
        while (layer.Children.Count >= 8) layer.Children.RemoveAt(0);

        var panel = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = emoji, FontSize = 38, HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(title) ? from : from + " · " + title,
            FontSize = 12,
            MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
        });

        var move = new TranslateTransform();
        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 8, 16, 10),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD0, 0x1C, 0x1C, 0x24)),
            Child = panel,
            RenderTransform = move,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(Random.Shared.Next(-140, 141), 0, 0, 0)
        };
        layer.Children.Add(card);

        var rise = new DoubleAnimation { From = 0, To = -110, Duration = new Duration(TimeSpan.FromMilliseconds(3200)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(rise, move);
        Storyboard.SetTargetProperty(rise, "Y");
        var fade = new DoubleAnimation { From = 1, To = 0, BeginTime = TimeSpan.FromMilliseconds(2200), Duration = new Duration(TimeSpan.FromMilliseconds(1000)) };
        Storyboard.SetTarget(fade, card);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(rise);
        sb.Children.Add(fade);
        sb.Completed += (s, a) => layer.Children.Remove(card);
        sb.Begin();
    }
}
