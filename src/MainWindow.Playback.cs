using System.Text.Json;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.ComponentModel;
using System.Globalization;
using Windows.Storage.Streams;
using Windows.Storage.Pickers;
using Windows.Graphics;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI;
using Windows.UI;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Text;
using System.Text.Json.Serialization;
using Windows.Storage;
using Windows.Media;
using Windows.Media.Playback;
using Microsoft.UI.Dispatching;
using DispatcherQueueHandler = Microsoft.UI.Dispatching.DispatcherQueueHandler;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Path = System.IO.Path;
using NAudio.Wave;
using System.Runtime.CompilerServices;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.CodeDom.Compiler;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Windows.Foundation;
using Resona.Models;
using Resona.Services;
using Resona.Views;
using Resona.Helpers;
using Resona.Converters;
using WinRT.Interop;

namespace Resona;

	// Lecture : lancement d'un son, minuteur de position, boutons lecture / suivant / precedent, repetition.
	public sealed partial class MainWindow
	{
		private void SetupPositionTimer()
		{
			_positionTimer = new DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(33.0)
			};
			_positionTimer.Tick += delegate
			{
				RefreshWindowHiddenState();
				if (!_isWindowHidden)
				{
					TickAudioReactiveTheme();
					TickNowPlayingEqualizer();
				}
				UpdatePositionTimerInterval();
				double listenedSeconds = TakeListenedSeconds();
				if (_togetherActive) { TickTogether(); return; }
				// Garde-fou : un chargement qui n'a jamais rendu la main ne doit pas figer la barre.
				if (_trackLoading && Environment.TickCount64 - _trackLoadStartTick > 30000) _trackLoading = false;
				if (!_isSliderDragging)
				{
					TimeSpan currentPosition = ApplySeekHold(App.AudioEngine.CurrentPosition);
					TimeSpan duration = App.AudioEngine.TotalDuration;
					if (duration.TotalSeconds <= 0.0 && currentPosition.TotalSeconds > 0.0)
					{
						duration = currentPosition;
					}
					if (!(duration.TotalSeconds <= 0.0))
					{
						if (!_trackLoading && currentPosition.TotalSeconds > ((RangeBase)ProgressSlider).Maximum)
						{
							((RangeBase)ProgressSlider).Maximum = currentPosition.TotalSeconds;
							TotalTimeText.Text = FormatTime(TimeSpan.FromSeconds(((RangeBase)ProgressSlider).Maximum));
						}
						if (MiniProgressSlider != (Slider)null && ((RangeBase)MiniProgressSlider).Maximum != ((RangeBase)ProgressSlider).Maximum)
						{
							((RangeBase)MiniProgressSlider).Maximum = ((RangeBase)ProgressSlider).Maximum;
						}
						if (!_trackLoading && Math.Abs(((RangeBase)ProgressSlider).Value - currentPosition.TotalSeconds) > 0.05)
						{
							((RangeBase)ProgressSlider).Value = currentPosition.TotalSeconds;
							if (MiniProgressSlider != (Slider)null)
							{
								((RangeBase)MiniProgressSlider).Value = currentPosition.TotalSeconds;
							}
						}
						string text = FormatTime(currentPosition);
						if (!_trackLoading && CurrentTimeText.Text != text)
						{
							CurrentTimeText.Text = text;
							if (MiniCurrentTimeText != null) MiniCurrentTimeText.Text = text;
						}
						if (_queueIndex >= 0 && _queueIndex < _queue.Count)
						{
							Track track = _queue[_queueIndex];
							if (track.Duration.TotalSeconds <= 0.0)
							{
								track.Duration = duration;
								App.Cache.UpsertTrackAsync(track);
							}
						}
						TickSyncedLyrics(currentPosition);
						if ((App.Settings.Current.EnableCrossfade || App.Settings.Current.PartyModeEnabled) && _playbackMode != PlaybackMode.Off && !_crossfadeTriggered && !App.AudioEngine.IsFadingOut && (int)App.AudioEngine.State == 1 && duration.TotalSeconds > 0.0 && _queue.Count > 0 && _queueIndex >= 0
							&& Environment.TickCount64 - _lastCrossfadeTriggerTick > 4000 && Environment.TickCount64 - _lastSeekTick > 2500          // anti-rebond : pas de 2e transition juste apres une transition
							&& currentPosition.TotalSeconds > 2.0                                  // le son vient reellement de demarrer (evite de lire l'etat de l'ancien son)
							&& App.AudioEngine.CurrentTrack != null && App.AudioEngine.CurrentTrack.FilePath == App.NowPlayingFilePath)   // le moteur joue bien le son affiche
						{
							double num = GetEffectiveCrossfadeMs();
							double num2 = num / 1000.0;
							// Mode soiree : on enchaine AVANT la fin audible du son (meme s'il reste de l'audio), sauf sur les sons tres courts.
							if (App.Settings.Current.PartyModeEnabled && duration.TotalSeconds > 30.0) num2 += PartyEarlyCutSeconds;
							// Fin "utile" du son (avant les silences de fin quand l'option est active) : le fondu enchaine demarre avant le silence.
							TimeSpan effectiveEnd = App.AudioEngine.EffectiveEnd;
							double num3 = (effectiveEnd > TimeSpan.Zero ? effectiveEnd : duration).TotalSeconds - currentPosition.TotalSeconds;
							if (num3 <= num2 && num3 > 0.2)
							{
								_crossfadeTriggered = true;
								_lastCrossfadeTriggerTick = Environment.TickCount64;
								Resona.Services.LogService.Write("Playback", $"Enchainement automatique : position {currentPosition.TotalSeconds:0.0}s, fin utile {effectiveEnd.TotalSeconds:0.0}s, duree {duration.TotalSeconds:0.0}s ({App.AudioEngine.CurrentTrack?.Title})");
								((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
								{
									NextButton_Click(null, null);
								});
							}
						}
						if ((int)App.AudioEngine.State == 1)
						{
							App.PlayStats.AddListenTime(TimeSpan.FromSeconds(listenedSeconds));
							App.PlayHistory.AddListenTime(listenedSeconds);
						}
					}
				}
			};
			_positionTimer.Start();
		}

		private static string FormatTime(TimeSpan t)
		{
			return (t.TotalHours >= 1.0) ? t.ToString("h\\:mm\\:ss") : t.ToString("m\\:ss");
		}

		// Mode soiree : duree de fondu fixe (non reglable) et avance de la transition sur la fin audible du son.
		private const int PartyCrossfadeMs = 3000;
		private const double PartyEarlyCutSeconds = 6.0;

		/// <summary>Duree du fondu enchaine en ms (le reglage s'appelle "Seconds" mais est stocke en ms). Mode soiree : valeur fixe, le reglage de l'utilisateur est ignore.</summary>
		private static int GetEffectiveCrossfadeMs()
		{
			var s = App.Settings.Current;
			return s.PartyModeEnabled ? PartyCrossfadeMs : s.CrossfadeDurationSeconds;
		}

		private void UpdateIsPlayingGlobally(string filePath, bool isPlaying)
		{
			Track track = _queue.FirstOrDefault((Track x) => x.FilePath == filePath);
			if (track != null)
			{
				UpdateSMTCInfo(track, isPlaying);
			}
			if (string.IsNullOrEmpty(filePath))
			{
				return;
			}
			foreach (Track item in _library.Where((Track x) => x.FilePath == filePath))
			{
				item.IsPlaying = isPlaying;
			}
			foreach (Track item2 in _queue.Where((Track x) => x.FilePath == filePath))
			{
				item2.IsPlaying = isPlaying;
			}
			if ((Page)_libraryPageInstance != (Page)null)
			{
				foreach (Track item3 in _libraryPageInstance.FilteredTracks.Where((Track x) => x.FilePath == filePath))
				{
					item3.IsPlaying = isPlaying;
				}
			}
			if ((Page)_queuePageInstance != (Page)null)
			{
				foreach (Track item4 in _queuePageInstance.DisplayedTracks.Where((Track x) => x.FilePath == filePath))
				{
					item4.IsPlaying = isPlaying;
				}
			}
			if (!((Page)_playlistsPageInstance != (Page)null))
			{
				return;
			}
			foreach (Track item5 in _playlistsPageInstance.DisplayedTracks.Where((Track x) => x.FilePath == filePath))
			{
				item5.IsPlaying = isPlaying;
			}
		}

		public async void PlayTrack(Track track, List<Track>? queue = null, bool isGoingBack = false, bool isGoingForward = false, string? sourceName = null, bool fromManualQueue = false)
		{
			bool manualSkip = _manualSkipPending;
			// Vrai uniquement quand c'est le minuteur qui enchaine (fin de son proche) : seul cas ou le mode DJ cale la transition sur les temps.
			// Clic sur un son, suivant / precedent : lancement manuel = simple fondu.
			bool autoMix = _crossfadeTriggered;
			_manualSkipPending = false;
			// Sens des animations de la grosse cover : retour arriere (bouton precedent, y compris hors aleatoire) ou non.
			bool animBack = isGoingBack || _prevNavPending;
			_prevNavPending = false;
			Track old = _queue.FirstOrDefault((Track t) => t.Id == _nowPlayingId);
			if (old != null)
			{
				if (isGoingBack)
				{
					_playbackFuture.Push(old);
				}
				else if (isGoingForward)
				{
					_playbackHistory.Push(old);
				}
				else
				{
					_playbackHistory.Push(old);
					_playbackFuture.Clear();
				}
			}
			if (!manualSkip && App.NowPlayingFilePath != null)
			{
				UpdateIsPlayingGlobally(App.NowPlayingFilePath, isPlaying: false);
			}
			bool queueChanged = false;
			if (queue != null && !fromManualQueue)
			{
				if (_queue != queue)
				{
					queueChanged = true;
				}
				_queue = queue;
			}
			if (!fromManualQueue && _playbackMode == PlaybackMode.Shuffle)
			{
				if (queueChanged)
				{
					RegenerateShuffleUpcoming();
				}
				else if (!isGoingForward && !isGoingBack)
				{
					int idx = _shuffleUpcoming.FindIndex((Track t) => t.Id == track.Id);
					if (idx >= 0)
					{
						_shuffleUpcoming.RemoveRange(0, idx + 1);
					}
					else
					{
						_shuffleUpcoming.RemoveAll((Track t) => t.Id == track.Id);
					}
					_playbackFuture.Clear();
				}
			}
			else if (_queue == null)
			{
				_queue = _library;
			}
			_isCurrentlyPlayingManualQueue = fromManualQueue;
			if (!fromManualQueue)
			{
				_queueIndex = _queue.FindIndex((Track t) => t.Id == track.Id);
				if (sourceName != null)
				{
					_queueSourceName = sourceName;
				}
			}
			_currentIndex = _library.FindIndex((Track t) => t.Id == track.Id);
			AppSettings settings = App.Settings.Current;
			_nowPlayingId = track.Id;
			_nowPlayingTrack = track;
			_nowPlayingFilePath = track.FilePath;
			if (_togetherActive) { TogetherPlayFromPlayTrack(track); return; }
			bool earlyNp = false;   // vrai si la pochette / le fond du mode "grosse cover" ont deja ete mis a jour avec les textes
			if (manualSkip)
			{
				// Mise à jour légère immédiate, puis courte attente : si un autre clic arrive, on abandonne ce son
				// sans rien calculer (la file / l'index sont déjà à jour pour le clic suivant).
				SetNowPlayingTextAnimated(track);
				// Mise en surbrillance immédiate dans la liste (mêmes instances que la file), en même temps que les infos du lecteur
				if (old != null && old != track) old.IsPlaying = false;
				track.IsPlaying = true;
				// Couleur du gradient du lecteur : mise à jour immédiate (comme les textes), sans attendre le délai ci-dessous
				UpdatePlayerBarColorAsync(track);
				// Mode "grosse cover" : pochette centrale, fond flou et animation en meme temps que les textes
				earlyNp = TryEarlyNowPlayingUpdate(track, animBack);
				// Pochette du lecteur : mise à jour immédiate aussi, en même temps que les textes et le gradient
				if (!string.IsNullOrEmpty(track.CoverArtPath))
				{
					SetPlayerCover(track.CoverArtPath);
				}
				else
				{
					ClearPlayerCover();
				}
				int skipToken = ++_skipDebounceToken;
				await Task.Delay(120);
				if (skipToken != _skipDebounceToken)
				{
					return;
				}
				if (App.NowPlayingFilePath != null)
				{
					UpdateIsPlayingGlobally(App.NowPlayingFilePath, isPlaying: false);
				}
			}
			_crossfadeTriggered = false;
			App.AudioEngine.CancelFade();
			App.NowPlayingId = track.Id;
			App.NowPlayingFilePath = track.FilePath;
			UpdateIsPlayingGlobally(track.FilePath, isPlaying: true);
			SetNowPlayingTextAnimated(track);   // fondu enchaine titre / artiste / album (MainWindow.TrackTransition.cs)
			UpdateMiniPlayerUI(track);
			App.DiscordRpc?.UpdatePresence(track, isPlaying: true, position: TimeSpan.Zero);   // nouveau son : la barre Discord repart de 0
			_ = UpdateNowPlayingFavoriteIconAsync(track.Id);
			PlayPauseIcon.Glyph = "\ue769";
			((FrameworkElement)PlayPauseIcon).Margin = new Thickness(0.0);
			if (MiniPlayPauseIcon != (FontIcon)null)
			{
				((FrameworkElement)MiniPlayPauseIcon).Margin = new Thickness(0.0);
			}
			if (MiniPlayPauseIcon != (FontIcon)null)
			{
				MiniPlayPauseIcon.Glyph = "\ue769";
			}
			UpdateTaskbarPlayPauseIcon(true);
			_trackLoading = true; _trackLoadStartTick = Environment.TickCount64; _trackLoadSeq++;
			// Reprise a une position (rejouer apres la fin d'un son, fin de session) : la barre affiche tout de suite cette position au lieu de passer par 0:00.
			double initSec = (_resumeForPath != null && _resumeStartAt.HasValue && string.Equals(_resumeForPath, track.FilePath, StringComparison.OrdinalIgnoreCase)) ? _resumeStartAt.Value.TotalSeconds : 0.0;
			((RangeBase)ProgressSlider).Maximum = Math.Max(track.Duration.TotalSeconds, 1.0);
			((RangeBase)ProgressSlider).Value = initSec;
			if (MiniProgressSlider != (Slider)null)
			{
				((RangeBase)MiniProgressSlider).Maximum = ((RangeBase)ProgressSlider).Maximum;
				((RangeBase)MiniProgressSlider).Value = initSec;
			}
			TotalTimeText.Text = FormatTime(track.Duration);
			if (MiniTotalTimeText != null) MiniTotalTimeText.Text = FormatTime(track.Duration);
			CurrentTimeText.Text = FormatTime(TimeSpan.FromSeconds(initSec));
			if (MiniCurrentTimeText != null) MiniCurrentTimeText.Text = FormatTime(TimeSpan.FromSeconds(initSec));
			ShowPlayerBar();
			if (!string.IsNullOrEmpty(track.CoverArtPath))
			{
				if (!manualSkip)
				{
					SetPlayerCover(track.CoverArtPath);
				}
			}
			else
			{
				if (!manualSkip)
				{
					ClearPlayerCover();
				}
				if (settings.AutoFetchMissingCovers)
				{
					FindMissingCoverAsync(track);
				}
			}
			if (!manualSkip)
			{
				UpdatePlayerBarColorAsync(track);
				// Mode "grosse cover" : pochette centrale, fond flou et animation en meme temps que les textes
				earlyNp = TryEarlyNowPlayingUpdate(track, animBack);
			}
			// Mises à jour d'interface secondaires (pages, Up Next, pochette, couleurs, paroles) : reportées à priorité basse
			// pour que l'audio démarre sans attendre ; ignorées si un son plus récent a pris la place entre-temps.
			((Window)this).DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, (DispatcherQueueHandler)(() =>
			{
			if (_nowPlayingId != track.Id)
			{
				return;
			}
			_libraryPageInstance?.SetNowPlayingId(track.Id, track.FilePath);
			object content = ((ContentControl)ContentFrame).Content;
			if (content is PlaylistDetailPage pdp)
			{
				pdp.SetNowPlayingId(track.Id, track.FilePath);
			}
			content = ((ContentControl)ContentFrame).Content;
			if (content is PlaylistsPage pp)
			{
				pp.SetNowPlayingId(track.Id, track.FilePath);
			}
			content = ((ContentControl)ContentFrame).Content;
			if (content is QueuePage qp)
			{
				qp.SetNowPlayingId(track.Id, track.FilePath);
			}
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				UpdateUpNextPanel();
			});
			content = ((ContentControl)ContentFrame).Content;
			if (content is AlbumsPage ap)
			{
				ap.SetNowPlayingId(track.Id, track.FilePath);
			}
			content = ((ContentControl)ContentFrame).Content;
			if (content is ArtistsPage arp)
			{
				arp.SetNowPlayingId(track.Id, track.FilePath);
			}
			content = ((ContentControl)ContentFrame).Content;
			if (content is GenresPage gp)
			{
				gp.SetNowPlayingId(track.Id, track.FilePath);
			}
			content = ((ContentControl)ContentFrame).Content;
			if (content is FoldersPage fp)
			{
				fp.SetNowPlayingId(track.Id, track.FilePath);
			}
			content = ((ContentControl)ContentFrame).Content;
			if (content is NowPlayingPage npp && !earlyNp)
			{
				npp.UpdateTrackInfo(track);
			}
			if (App.Settings.Current.AutoOpenNowPlaying && !earlyNp)
			{
				NavigateToNowPlaying(track, animBack);
			}
			_lrcLines.Clear();
			_lrcCurrentIndex = -1;
			UpdateLyricsOverlayTrackInfo(track);
			if (settings.LyricsEnabled)
			{
				if (Resona.Services.LyricsOverrideService.TryGet(track.FilePath, out var pickedLyrics))
				{
					// Paroles choisies a la main (selecteur) : elles priment sur le cache et sur toute recherche automatique.
					track.Lyrics = pickedLyrics.Lyrics;
					track.LyricsSynced = pickedLyrics.Synced;
					LoadLyricsAsync(track.Lyrics, track.LyricsSynced);
				}
				else if (!string.IsNullOrEmpty(track.Lyrics))
				{
					// Texte en cache : on retire le titre de page recopie par certaines sources puis on verifie qu'il est coherent avec le
					// morceau (assez de contenu, horodatages dans la duree). Sinon on l'ecarte et on relance la recherche.
					string cleanedCachedLyrics = App.Lyrics.SanitizeLyricsText(track.Lyrics, track.Artist, track.Title);
					bool cachedLyricsOk = Resona.Services.LyricsService.IsPlausibleForTrack(cleanedCachedLyrics, track.LyricsSynced, track.Duration);
					if (cachedLyricsOk) track.Lyrics = cleanedCachedLyrics;
					if (!cachedLyricsOk)
					{
						track.Lyrics = null;
						track.LyricsSynced = false;
						if (!track.IsExternal) { _ = App.Cache.UpdateLyricsAsync(track); }
						FindMissingLyricsAsync(track);
					}
					else
					{
						LoadLyricsAsync(track.Lyrics, track.LyricsSynced);
					}
				}
				else
				{
					FindMissingLyricsAsync(track);
				}
			}
			}));
			try
			{
				int loadSeq = _trackLoadSeq;
				// Son ouvert depuis Windows et jamais analyse : on calcule son gain AVANT de lancer la lecture pour que la normalisation
				// s'applique des la premiere note (sinon il demarrerait sans correction puis sauterait en volume).
				// Valable aussi pour un son de la bibliotheque que l'analyse de fond n'a pas encore atteint : il passe EN PRIORITE (priorite normale,
				// et partage l'analyse si elle est deja en cours pour ce son), puis la lecture demarre et l'analyse de fond reprend son cours.
				if (settings.NormalizationEnabled && !track.IsAnalyzed)
				{
					try
					{
						track.NormalizationGainDb = await App.Normalization.AnalyzeAsync(track.FilePath, highPriority: true);
						track.IsAnalyzed = true;
						if (!track.IsExternal) { _ = App.Cache.UpsertTrackAsync(track); }
					}
					catch { }
				}
				double gainToApply = (settings.NormalizationEnabled ? track.NormalizationGainDb : 0.0);
				ContentDialog downloadDialog = null;
				TextBlock statusText = null;
				int crossfadeMs = 0;
				if ((App.Settings.Current.EnableCrossfade || App.Settings.Current.PartyModeEnabled) && (int)App.AudioEngine.State == 1)
				{
					crossfadeMs = GetEffectiveCrossfadeMs();
				}
				TimeSpan? resumeAt = null;
				bool resumePaused = false;
				if (_resumeForPath != null && string.Equals(_resumeForPath, track.FilePath, StringComparison.OrdinalIgnoreCase)) { resumeAt = _resumeStartAt; resumePaused = _resumeStartPaused; }
				_resumeForPath = null; _resumeStartAt = null; _resumeStartPaused = false;
				await App.AudioEngine.PlayAsync(track, settings.ExclusiveAudioMode, gainToApply, delegate(string line)
				{
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						if (downloadDialog == (ContentDialog)null)
						{
							statusText = new TextBlock
							{
								Text = line,
								TextWrapping = TextWrapping.Wrap
							};
							StackPanel val = new StackPanel
							{
								Spacing = 10.0
							};
							((Panel)val).Children.Add((UIElement)new ProgressRing
							{
								IsActive = true,
								HorizontalAlignment = HorizontalAlignment.Center
							});
							((Panel)val).Children.Add((UIElement)statusText);
							downloadDialog = new ContentDialog
							{
								Title = "Installation des codecs audio (FFmpeg)...",
								Content = val,
								XamlRoot = ((UIElement)ContentFrame).XamlRoot
							};
							downloadDialog.ShowAsync();
						}
						else
						{
							statusText.Text = line;
						}
					});
				}, crossfadeMs, startAt: resumeAt, startPaused: resumePaused, beatMix: autoMix);
				// Le moteur joue maintenant le nouveau son : la barre peut de nouveau suivre sa position (sauf si un autre chargement a pris le relais).
				if (loadSeq == _trackLoadSeq) _trackLoading = false;
				if (downloadDialog != (ContentDialog)null)
				{
					downloadDialog.Hide();
				}
				TimeSpan actualDuration = App.AudioEngine.TotalDuration;
				if (actualDuration.TotalSeconds > 0.0 && Math.Abs((actualDuration - track.Duration).TotalSeconds) > 1.0)
				{
					track.Duration = actualDuration;
					((RangeBase)ProgressSlider).Maximum = Math.Max(actualDuration.TotalSeconds, 1.0);
					if (MiniProgressSlider != (Slider)null)
					{
						((RangeBase)MiniProgressSlider).Maximum = ((RangeBase)ProgressSlider).Maximum;
					}
					TotalTimeText.Text = FormatTime(actualDuration);
					App.Cache.UpsertTrackAsync(track);
				}
			}
			catch (Exception ex)
			{
				_trackLoading = false;
				ContentDialog errorDialog = new ContentDialog
				{
					CenterCloseButton = true,
					Title = Strings.Current.IsFr ? "Lecture impossible" : "Playback failed",
					Content = (Strings.Current.IsFr ? "Impossible de lire ce fichier : " : "Unable to play this file: ") + ex.Message,
					CloseButtonText = "OK",
					XamlRoot = ((UIElement)ContentFrame).XamlRoot
				};
				errorDialog.ShowAsync();
				return;
			}
				if (_nowPlayingId != track.Id)
			{
				// Demande de lecture dépassée par un son plus récent (enchaînement rapide) : rien de plus à faire
				return;
			}
			App.PlayStats.RecordPlay(track.Id);
			App.PlayHistory.BeginPlay(track);
			if (_queueIndex >= 0 && _queueIndex + 1 < _queue.Count)
			{
				Track next = _queue[_queueIndex + 1];
				App.AudioEngine.PrewarmOpus(next.FilePath, next.Duration);
			}
			if (!settings.NormalizationEnabled || track.IsAnalyzed)
			{
				return;
			}
			Task.Run(async delegate
			{
				try
				{
					double gain = await App.Normalization.AnalyzeAsync(track.FilePath);
					track.NormalizationGainDb = gain;
					track.IsAnalyzed = true;
					App.Cache.UpsertTrackAsync(track);
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						if (_nowPlayingId == track.Id)
						{
							App.AudioEngine.SetNormalizationGain(gain);
						}
					});
				}
				catch
				{
					track.NormalizationGainDb = 0.0;
				}
			});
		}

		private void SetPlayerCover(string path)
		{
			// Fondu enchaine de la pochette du lecteur (appel imbrique pendant l'application : directement)
			if (_fadeApplying) { SetPlayerCoverCore(path); return; }
			// Les pixels sont d'abord charges en memoire, puis la cover est echangee (MainWindow.PlayerCoverLoad.cs).
			int request = ++_playerCoverRequest;
			Task load = PlayerCoverCache.LoadAsync(path);
			if (load.IsCompleted) ApplyPlayerCover(path);
			else _ = ApplyPlayerCoverWhenLoadedAsync(path, load, request);
		}

		private void SetPlayerCoverCore(string path)
		{
			try
			{
				// Fichier absent ou vide : on affiche la pochette par defaut (icone musique) au lieu d'une zone vide.
				if (!File.Exists(path) || new FileInfo(path).Length == 0)
				{
					ClearPlayerCover();
					return;
				}
				// Cas normal : pixels deja en memoire. Repli (chargement en echec ou trop long) : image chargee depuis le fichier, comme avant.
				WriteableBitmap? loaded = PlayerCoverCache.TryGet(path);
				BitmapImage? bitmap = loaded == null ? CoverCacheService.GetBitmap(path, 140) : null;
				var coverBrush = new ImageBrush { Stretch = Stretch.UniformToFill };
				// La cover n'est montrée (fondu d'entrée) qu'une fois son image chargée : sinon, la première fois qu'une pochette est affichée,
				// elle se décode en pleine apparition et surgit d'un coup (flash). Déjà décodée (cache) : prête tout de suite.
				var coverReady = new TaskCompletionSource();
				_coverReadyTask = coverReady.Task;
				coverBrush.ImageOpened += (s, e) => coverReady.TrySetResult();
				coverBrush.ImageFailed += (s, e) => coverReady.TrySetResult();
				if (loaded != null || (bitmap != (BitmapImage)null && bitmap.PixelWidth > 0)) coverReady.TrySetResult();
				// Image presente mais impossible a decoder (fichier corrompu, mauvais format) : meme rendu qu'un son sans pochette.
				coverBrush.ImageFailed += (s, e) =>
				{
					if (ReferenceEquals(NowPlayingCoverBorder.Background, coverBrush)) ClearPlayerCover();
				};
				if (loaded != null)
				{
					coverBrush.ImageSource = loaded;
					NowPlayingCoverBorder.Background = (Brush)coverBrush;
				}
				else if (bitmap != (BitmapImage)null)
				{
					coverBrush.ImageSource = (ImageSource)bitmap;
					NowPlayingCoverBorder.Background = (Brush)coverBrush;
				}
				else
				{
					var fallbackBitmap = new BitmapImage(new Uri(path));
					fallbackBitmap.ImageFailed += (s, e) =>
					{
						if (ReferenceEquals(NowPlayingCoverBorder.Background, coverBrush)) ClearPlayerCover();
					};
					coverBrush.ImageSource = (ImageSource)fallbackBitmap;
					NowPlayingCoverBorder.Background = (Brush)coverBrush;
				}
				((UIElement)NowPlayingPlaceholderIcon).Visibility = Visibility.Collapsed;
				NowPlayingCover.Source = null;
			}
			catch
			{
				ClearPlayerCover();
			}
		}

		/// <summary>Pochette par defaut du lecteur (son sans pochette) : tuile neutre bien visible + icone musique, jamais de zone vide.</summary>
		private void ClearPlayerCover()
		{
			if (_fadeApplying) { ClearPlayerCoverCore(); return; }
			_playerCoverRequest++;   // une cover encore en cours de chargement ne doit plus s'appliquer
			CancelPlayerCoverOverlay();   // ni une transition en cours
			FadeSwap(NowPlayingCoverBorder, "", ClearPlayerCoverCore, 0, false);
		}

		private void ClearPlayerCoverCore()
		{
			NowPlayingCoverBorder.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
			NowPlayingPlaceholderIcon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
			((UIElement)NowPlayingPlaceholderIcon).Opacity = 0.6;
			((UIElement)NowPlayingPlaceholderIcon).Visibility = Visibility.Visible;
			NowPlayingCover.Source = null;
		}

		public void TogglePlayPause()
		{
			PlayPauseButton_Click(this, new RoutedEventArgs());
		}

		private bool _localTrackEnded;          // le son local est arrive a sa fin (lecture simple) : le moteur est arrete et ne repart pas avec un simple Resume
		private string? _resumeForPath;         // reprise pilotee (fin de session, rejouer apres la fin) : position / pause a appliquer au prochain PlayTrack de ce fichier
		private TimeSpan? _resumeStartAt;
		private bool _resumeStartPaused;

		/// <summary>
		/// Lecture simple : le son vient de se terminer et le moteur s'est arrete. Lecture, ou un clic sur la barre de progression, doit le relancer
		/// (depuis le debut / depuis l'endroit clique) : on le recharge comme n'importe quel son, un simple Resume ne repart pas sur un flux fini.
		/// </summary>
		private bool TryReplayEndedLocalTrack(double startSeconds)
		{
			if (_togetherActive || !_localTrackEnded || (int)App.AudioEngine.State != 0) return false;
			Track? t = _nowPlayingTrack;
			var engineTrack = App.AudioEngine.CurrentTrack;
			if (t == null || engineTrack == null || !string.Equals(engineTrack.FilePath, t.FilePath, StringComparison.OrdinalIgnoreCase)) return false;
			_localTrackEnded = false;
			_resumeForPath = t.FilePath;
			_resumeStartAt = startSeconds > 0.5 ? TimeSpan.FromSeconds(startSeconds) : null;
			_resumeStartPaused = false;
			PlayTrack(t, _queue.Count > 0 ? _queue : null);
			return true;
		}

		public void SetShuffleModeAndPlay(Track track, List<Track> queue, string? sourceName = null)
		{
			_playbackMode = PlaybackMode.Shuffle;
			UpdateRepeatButtonVisual();
			TogetherBroadcastPlaybackMode();
			PlayTrack(track, queue, false, false, sourceName);
			RegenerateShuffleUpcoming();
		}

		private void RepeatButton_Click(object sender, RoutedEventArgs e)
		{
			// Fin d'un appui long (menu des modes, MainWindow.RepeatMenu.cs) : le choix est deja fait, pas de changement de mode en plus.
			if (ConsumeRepeatLongPress()) return;
			RepeatButton_ClickCore();
		}

		private void RepeatButton_ClickCore()
		{
			PlaybackMode playbackMode = _playbackMode;
			bool flag = false;
			PlaybackMode playbackMode2 = playbackMode switch
			{
				PlaybackMode.Off => PlaybackMode.RepeatAll, 
				PlaybackMode.RepeatAll => PlaybackMode.RepeatOne, 
				PlaybackMode.RepeatOne => PlaybackMode.Shuffle, 
				_ => PlaybackMode.Off, 
			};
			bool flag2 = false;
			_playbackMode = playbackMode2;
			if (_playbackMode == PlaybackMode.Shuffle)
			{
				RegenerateShuffleUpcoming();
			}
			App.Settings.Current.SavedPlaybackMode = (int)_playbackMode;
			App.Settings.SaveAsync();
			UpdateRepeatButtonVisual();
			UpdatePlayerButtonsColor();
			TogetherBroadcastPlaybackMode();   // en session, l'ami prend le meme mode
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				UpdateUpNextPanel();
			});
		}

		private Track PickRandomTrack()
		{
			if (_queue.Count <= 1)
			{
				return _queue.FirstOrDefault();
			}
			if (_shuffleUpcoming.Count == 0)
			{
				RegenerateShuffleUpcoming(includeCurrent: true);
			}
			if (_shuffleUpcoming.Count == 0)
			{
				return _queue.FirstOrDefault();
			}
			Track result = _shuffleUpcoming[0];
			_shuffleUpcoming.RemoveAt(0);
			return result;
		}

		private void UpdateRepeatButtonVisual()
		{
			((UIElement)RepeatOneBadge).Visibility = Visibility.Collapsed;
			if (MiniRepeatOneBadge != (TextBlock)null)
			{
				((UIElement)MiniRepeatOneBadge).Visibility = Visibility.Collapsed;
			}
			switch (_playbackMode)
			{
			case PlaybackMode.Off:
				RepeatIcon.Glyph = "\ue8ee";
				((IconElement)RepeatIcon).Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
				if (MiniRepeatIcon != (FontIcon)null)
				{
					MiniRepeatIcon.Glyph = "\ue8ee";
					((UIElement)MiniRepeatIcon).Opacity = 0.5;
					((IconElement)MiniRepeatIcon).Foreground = (Brush)new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)180, (byte)180, (byte)180));
				}
				ToolTipService.SetToolTip((DependencyObject)RepeatButton, (object)(Strings.Current.IsFr ? "Lecture simple" : "Normal playback"));
				break;
			case PlaybackMode.RepeatAll:
				RepeatIcon.Glyph = "\ue8ee";
				((IconElement)RepeatIcon).Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"];
				if (MiniRepeatIcon != (FontIcon)null)
				{
					MiniRepeatIcon.Glyph = "\ue8ee";
					((UIElement)MiniRepeatIcon).Opacity = 1.0;
					((IconElement)MiniRepeatIcon).Foreground = (Brush)new SolidColorBrush(Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
				}
				ToolTipService.SetToolTip((DependencyObject)RepeatButton, (object)(Strings.Current.IsFr ? "Répéter la liste" : "Repeat all"));
				break;
			case PlaybackMode.RepeatOne:
				RepeatIcon.Glyph = "\ue8ee";
				((IconElement)RepeatIcon).Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"];
				if (MiniRepeatIcon != (FontIcon)null)
				{
					MiniRepeatIcon.Glyph = "\ue8ee";
					((UIElement)MiniRepeatIcon).Opacity = 1.0;
					((IconElement)MiniRepeatIcon).Foreground = (Brush)new SolidColorBrush(Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
				}
				((UIElement)RepeatOneBadge).Visibility = Visibility.Visible;
				if (MiniRepeatOneBadge != (TextBlock)null)
				{
					((UIElement)MiniRepeatOneBadge).Visibility = Visibility.Visible;
				}
				ToolTipService.SetToolTip((DependencyObject)RepeatButton, (object)(Strings.Current.IsFr ? "Répéter ce morceau" : "Repeat one"));
				break;
			case PlaybackMode.Shuffle:
				RepeatIcon.Glyph = "\ue8b1";
				((IconElement)RepeatIcon).Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"];
				if (MiniRepeatIcon != (FontIcon)null)
				{
					MiniRepeatIcon.Glyph = "\ue8b1";
					((UIElement)MiniRepeatIcon).Opacity = 1.0;
					((IconElement)MiniRepeatIcon).Foreground = (Brush)new SolidColorBrush(Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
				}
				ToolTipService.SetToolTip((DependencyObject)RepeatButton, (object)(Strings.Current.IsFr ? "Lecture aléatoire" : "Shuffle"));
				break;
			}
		}

		private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
		{
			if (_togetherActive) { TogetherTogglePause(); return; }
			PlayPauseButtonLocal(sender, e);
		}

		private void PlayPauseButtonLocal(object sender, RoutedEventArgs e)
		{
			PlaybackState state = App.AudioEngine.State;
			PlaybackState val = state;
			if ((int)val > 0)
			{
				if ((int)val == 1)
				{
					App.AudioEngine.Pause();
					App.DiscordRpc?.UpdatePresence(App.AudioEngine.CurrentTrack, isPlaying: false);
					try
					{
						if (_smtc != (SystemMediaTransportControls)null)
						{
							_smtc.PlaybackStatus = MediaPlaybackStatus.Paused;
						}
					}
					catch
					{
					}
					PlayPauseIcon.Glyph = "\ue768";
					if (MiniPlayPauseIcon != (FontIcon)null)
					{
						MiniPlayPauseIcon.Glyph = "\ue768";
					}
					((FrameworkElement)PlayPauseIcon).Margin = new Thickness(2.0, 0.0, 0.0, 0.0);
					if (MiniPlayPauseIcon != (FontIcon)null)
					{
						((FrameworkElement)MiniPlayPauseIcon).Margin = new Thickness(2.0, 0.0, 0.0, 0.0);
					}
					UpdateTaskbarPlayPauseIcon(false);
					return;
				}
			}
			else
			{
				if (TryReplayEndedLocalTrack(0.0)) return;   // son fini en lecture simple : on le relance depuis le debut
				TimeSpan totalDuration = App.AudioEngine.TotalDuration;
				TimeSpan currentPosition = App.AudioEngine.CurrentPosition;
				if (totalDuration.TotalSeconds > 0.0 && currentPosition.TotalSeconds >= totalDuration.TotalSeconds - 0.5)
				{
					App.AudioEngine.Seek(TimeSpan.Zero);
				}
			}
			App.AudioEngine.Resume();
			App.DiscordRpc?.UpdatePresence(App.AudioEngine.CurrentTrack, isPlaying: true);
			try
			{
				if (_smtc != (SystemMediaTransportControls)null)
				{
					_smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
				}
			}
			catch
			{
			}
			PlayPauseIcon.Glyph = "\ue769";
			if (MiniPlayPauseIcon != (FontIcon)null)
			{
				MiniPlayPauseIcon.Glyph = "\ue769";
			}
			((FrameworkElement)PlayPauseIcon).Margin = new Thickness(0.0);
			if (MiniPlayPauseIcon != (FontIcon)null)
			{
				((FrameworkElement)MiniPlayPauseIcon).Margin = new Thickness(0.0);
			}
			UpdateTaskbarPlayPauseIcon(true);
		}

		private void NextButton_Click(object sender, RoutedEventArgs e)
		{
			_manualSkipPending = true;
			try { NextButtonCore(); }
			finally { _manualSkipPending = false; }
		}

		private void NextButtonCore()
		{
			if (_togetherActive) { TogetherNext(); return; }
			NextButtonLocal();
		}

		private void NextButtonLocal()
		{
			if (_manualQueue.Count > 0)
			{
				Track track = _manualQueue[0];
				RemoveFromQueue(track);
				PlayTrack(track, null, isGoingBack: false, isGoingForward: false, null, fromManualQueue: true);
			}
			else
			{
				if (_queue.Count == 0)
				{
					return;
				}
				if (_playbackMode == PlaybackMode.Shuffle)
				{
					if (_playbackFuture.Count > 0)
					{
						PlayTrack(_playbackFuture.Pop(), _queue, isGoingBack: false, isGoingForward: true);
					}
					else
					{
						PlayTrack(PickRandomTrack(), _queue, isGoingBack: false, isGoingForward: true);
					}
				}
				else if (_queueIndex < _queue.Count - 1)
				{
					PlayTrack(_queue[_queueIndex + 1], _queue);
				}
				else if (_playbackMode == PlaybackMode.RepeatAll)
				{
					PlayTrack(_queue[0], _queue);
				}
			}
		}

		private void PrevButton_Click(object sender, RoutedEventArgs e)
		{
			_manualSkipPending = true;
			try { PrevButtonCore(); }
			finally { _manualSkipPending = false; }
		}

		private void PrevButtonCore()
		{
			if (_togetherActive) { TogetherPrev(); return; }
			PrevButtonLocal();
		}

		private void PrevButtonLocal()
		{
			if (_queue.Count == 0)
			{
				return;
			}
			if (_playbackMode == PlaybackMode.Shuffle)
			{
				if (_playbackHistory.Count > 0)
				{
					Track track = _playbackHistory.Pop();
					PlayTrack(track, _queue, isGoingBack: true);
				}
				else
				{
					PlayTrack(PickRandomTrack(), _queue, isGoingBack: true);
				}
			}
			else if (_queueIndex > 0)
			{
				_prevNavPending = true;   // animations de la grosse cover dans l'autre sens
				PlayTrack(_queue[_queueIndex - 1], _queue);
			}
			else if (_playbackMode == PlaybackMode.RepeatAll)
			{
				_prevNavPending = true;   // animations de la grosse cover dans l'autre sens
				PlayTrack(_queue[_queue.Count - 1], _queue);
			}
		}

		public void SeekRelative(double seconds)
		{
			if (_togetherActive) { TogetherSeekRelative(seconds); return; }
			SeekRelativeLocal(seconds);
		}

		private void SeekRelativeLocal(double seconds)
		{
			TimeSpan totalDuration = App.AudioEngine.TotalDuration;
			if (totalDuration.TotalSeconds <= 0.0 && App.AudioEngine.CurrentTrack != null)
			{
				totalDuration = App.AudioEngine.CurrentTrack.Duration;
			}
			if (totalDuration.TotalSeconds <= 0.0)
			{
				return;
			}

			TimeSpan currentPosition = App.AudioEngine.CurrentPosition;
			double newSeconds = Math.Clamp(currentPosition.TotalSeconds + seconds, 0.0, totalDuration.TotalSeconds);
			TimeSpan target = TimeSpan.FromSeconds(newSeconds);

			_lastSeekTick = Environment.TickCount64;
			App.AudioEngine.Seek(target);
			BeginSeekHold(newSeconds);

			if (ProgressSlider != null)
			{
				((RangeBase)ProgressSlider).Value = newSeconds;
			}
			if (MiniProgressSlider != null)
			{
				((RangeBase)MiniProgressSlider).Value = newSeconds;
			}
			string timeStr = FormatTime(target);
			if (CurrentTimeText != null)
			{
				CurrentTimeText.Text = timeStr;
			}
			if (MiniCurrentTimeText != null)
			{
				MiniCurrentTimeText.Text = timeStr;
			}

			App.DiscordRpc?.UpdatePresence(App.AudioEngine.CurrentTrack, isPlaying: (int)App.AudioEngine.State == 1, position: target);
			TickSyncedLyrics(target);
		}

		private void AudioEngine_PlaybackStopped(object? sender, EventArgs e)
		{
			if (_togetherActive) return;
			AudioEnginePlaybackStoppedLocal(sender, e);
		}

		private void AudioEnginePlaybackStoppedLocal(object? sender, EventArgs e)
		{
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				TimeSpan currentPosition = App.AudioEngine.CurrentPosition;
				TimeSpan totalDuration = App.AudioEngine.TotalDuration;
				if (totalDuration.TotalSeconds > 0.0 && currentPosition.TotalSeconds >= totalDuration.TotalSeconds - 0.5) _localTrackEnded = true;   // fin naturelle du son
				if (totalDuration.TotalSeconds > 0.0 && currentPosition.TotalSeconds >= totalDuration.TotalSeconds - 0.5 && _queue.Count != 0 && _queueIndex >= 0)
				{
					switch (_playbackMode)
					{
					case PlaybackMode.RepeatOne:
						PlayTrack(_queue[_queueIndex], _queue);
						break;
					case PlaybackMode.Shuffle:
						if (_playbackFuture.Count > 0)
						{
							PlayTrack(_playbackFuture.Pop(), _queue, isGoingBack: false, isGoingForward: true);
						}
						else
						{
							PlayTrack(PickRandomTrack(), _queue, isGoingBack: false, isGoingForward: true);
						}
						break;
					case PlaybackMode.RepeatAll:
						PlayTrack(_queue[(_queueIndex + 1) % _queue.Count], _queue);
						break;
					case PlaybackMode.Off:
						PlayPauseIcon.Glyph = "\ue768";
						if (MiniPlayPauseIcon != (FontIcon)null)
						{
							MiniPlayPauseIcon.Glyph = "\ue768";
						}
						((FrameworkElement)PlayPauseIcon).Margin = new Thickness(2.0, 0.0, 0.0, 0.0);
						if (MiniPlayPauseIcon != (FontIcon)null)
						{
							((FrameworkElement)MiniPlayPauseIcon).Margin = new Thickness(2.0, 0.0, 0.0, 0.0);
						}
						UpdateTaskbarPlayPauseIcon();
						App.DiscordRpc?.UpdatePresence(App.AudioEngine.CurrentTrack ?? _nowPlayingTrack, isPlaying: false);   // fin du son : plus de compteur Discord
						break;
					}
				}
				else if ((int)App.AudioEngine.State != 1 && !_trackLoading)
				{
					App.DiscordRpc?.UpdatePresence(App.AudioEngine.CurrentTrack ?? _nowPlayingTrack, isPlaying: false);   // plus rien ne joue : pas de compteur qui defile
				}
			});
		}
	}
