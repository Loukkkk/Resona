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

	// Normalisation du volume : analyse des sons.
	public sealed partial class MainWindow
	{
		public void ApplyNormalizationSetting()
		{
		// Son en cours (y compris un son ouvert depuis Windows, absent de la bibliotheque : _currentIndex vaut alors -1).
		Track current = _nowPlayingTrack;
		if (current == null)
		{
		 return;
		 }
				bool on = App.Settings.Current.NormalizationEnabled;
				App.AudioEngine.SetNormalizationGain(on ? current.NormalizationGainDb : 0.0);
				if (on && current.IsExternal && !current.IsAnalyzed)
				{
					// Pas dans la bibliotheque : l'analyse de la bibliotheque ne le couvre pas, on l'analyse ici.
					_ = Task.Run(async () =>
					{
						try
						{
							double gain = await App.Normalization.AnalyzeAsync(current.FilePath);
							current.NormalizationGainDb = gain;
							current.IsAnalyzed = true;
							DispatcherQueue.TryEnqueue(() =>
							{
								if (_nowPlayingId == current.Id && App.Settings.Current.NormalizationEnabled)
								{
									App.AudioEngine.SetNormalizationGain(gain);
								}
							});
						}
						catch { }
					});
				}
			}

			/// <summary>Apres un scan (demarrage ou ajout de sons) : si la normalisation est activee et que des sons ne sont pas analyses, lance l'analyse.</summary>
			private void AutoAnalyzeLibraryIfNeeded()
			{
				try
				{
					if (!App.Settings.Current.NormalizationEnabled)
					{
						return;
					}
					DispatcherQueue.TryEnqueue(() =>
					{
						if (App.Settings.Current.NormalizationEnabled && _library.Any((Track t) => !t.IsAnalyzed))
						{
							AnalyzeWholeLibraryInBackground();
						}
					});
				}
				catch { }
			}

		public void AnalyzeWholeLibraryInBackground()
		{
			if (!DispatcherQueue.HasThreadAccess)
			{
				DispatcherQueue.TryEnqueue(() => AnalyzeWholeLibraryInBackground());
				return;
			}
			_ = AnalyzePendingTracksAsync();
		}

		// Tourne sur le fil de l'interface (la bibliotheque n'est lue que la) ; les analyses elles-memes tournent en arriere-plan.
		private async Task AnalyzePendingTracksAsync()
		{
			if (Interlocked.Exchange(ref _analysisRunning, 1) == 1)
			{
				return;   // une analyse est deja en cours : elle reprendra les sons ajoutes entre-temps
			}
			var failed = new System.Collections.Concurrent.ConcurrentDictionary<Track, bool>();
			try
			{
				// Tant qu'il reste des sons a analyser : ceux ajoutes pendant le lot precedent forment le lot suivant.
				while (true)
				{
					List<Track> pending = _library.Where((Track t) => !t.IsAnalyzed && !failed.ContainsKey(t)).ToList();
					if (pending.Count == 0)
					{
						break;
					}
					await AnalyzeTracksAsync(pending, failed);
					if (!App.Settings.Current.NormalizationEnabled)
					{
						break;
					}
				}
			}
			catch (Exception ex)
			{
				Resona.Services.LogService.Write("Normalization", ex, "analyse de la bibliotheque");
			}
			finally
			{
				Volatile.Write(ref _analysisRunning, 0);
			}
		}

		private async Task AnalyzeTracksAsync(List<Track> tracksToAnalyze, System.Collections.Concurrent.ConcurrentDictionary<Track, bool> failed)
		{
			Track? current = tracksToAnalyze.FirstOrDefault((Track t) => t.Id == _nowPlayingId);
			if (current != null)
			{
				tracksToAnalyze.Remove(current);
				tracksToAnalyze.Insert(0, current);
			}
			// Plus de fenetre bloquante : une petite bulle de progression (MainWindow.NormalizationProgress.cs), l'app reste utilisable.
			int totalToAnalyze = tracksToAnalyze.Count;
			bool showProgress = totalToAnalyze > 10;
			if (showProgress)
			{
				ShowNormalizationProgress(totalToAnalyze);
			}
			int processed = 0;
			using var dbLock = new SemaphoreSlim(1, 1);
			try
			{
				await Parallel.ForEachAsync(tracksToAnalyze, new ParallelOptions
				{
					MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 2, 8)
				}, async delegate(Track track, CancellationToken ct)
				{
					try
					{
						if (track.IsAnalyzed)
						{
							// Deja analyse entre-temps (son lance par l'utilisateur, analyse prioritaire) : on passe au suivant.
							ReportNormalizationProgress(Interlocked.Increment(ref processed), totalToAnalyze, showProgress);
							return;
						}
						// Pas d'analyse (decodage de tous les fichiers sur plusieurs coeurs) pendant une session d'ecoute a deux : elle fait saccader le flux audio temps reel.
						while (Resona.Social.ListenService.Instance.IsConnected) await Task.Delay(1500, ct);
						double gain = await App.Normalization.AnalyzeAsync(track.FilePath);
						track.NormalizationGainDb = gain;
						track.IsAnalyzed = true;
						await dbLock.WaitAsync(ct);
						try
						{
							await App.Cache.UpdateTrackAsync(track);
						}
						finally
						{
							dbLock.Release();
						}
						int currentProcessed = Interlocked.Increment(ref processed);
						ReportNormalizationProgress(currentProcessed, totalToAnalyze, showProgress);
						((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
						{
							if (App.Settings.Current.NormalizationEnabled && _nowPlayingId == track.Id)
							{
								App.AudioEngine.SetNormalizationGain(gain);
							}
						});
					}
					catch
					{
						failed[track] = true;   // pas de nouvel essai pendant ce passage (sinon boucle sans fin)
						ReportNormalizationProgress(Interlocked.Increment(ref processed), totalToAnalyze, showProgress);
					}
				});
			}
			finally
			{
				if (showProgress)
				{
					HideNormalizationProgress();   // quoi qu'il arrive, la bulle ne reste pas affichee
				}
			}
		}
	}
