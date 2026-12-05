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

	// Bibliotheque : chargement, ajouts et retraits, rescan, pochettes manquantes.
	public sealed partial class MainWindow
	{
		public async Task ReloadLibraryFromCacheAsync()
		{
			await LoadLibraryFromCacheAsync();
			RestoreSidebarSelection();
		}

		public List<Track> GetLibrarySnapshot()
		{
			lock (_dirtyLock)
			{
				return _library.ToList();
			}
		}

		public void AddTrackToLibrary(Track track)
		{
			if (track == null) return;
			AddTracksToLibrary(new[] { track });
		}

		public void AddTracksToLibrary(IEnumerable<Track> tracks)
		{
			if (tracks == null) return;
			bool changed = false;
			var newTracks = new List<Track>();
			lock (_dirtyLock)
			{
				foreach (var track in tracks)
				{
					int index = _library.FindIndex(t => string.Equals(t.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase));
					if (index >= 0)
					{
						_library[index] = track;
						changed = true;
					}
					else
					{
						_library.Add(track);
						newTracks.Add(track);
						changed = true;
					}

					for (int i = 0; i < _queue.Count; i++)
					{
						if (string.Equals(_queue[i].FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase))
						{
							_queue[i] = track;
						}
					}
				}
			}
			if (changed)
			{
				RefreshAllLibraryViews();
				if (newTracks.Count > 0)
				{
					FetchMissingCoversInBackgroundAsync(newTracks);
				}
				// Sons ajoutes ou modifies pendant la session (surveillance des dossiers) : a normaliser sans attendre le prochain lancement.
				AutoAnalyzeLibraryIfNeeded();
			}
		}

		public void RemoveTracksFromLibrary(IEnumerable<string> filePaths)
		{
			if (filePaths == null) return;
			var set = new HashSet<string>(filePaths, StringComparer.OrdinalIgnoreCase);
			int removed = 0;
			lock (_dirtyLock)
			{
				removed = _library.RemoveAll(t => set.Contains(t.FilePath));
			}
			if (removed > 0)
			{
				RefreshAllLibraryViews();
			}
		}

		public void RefreshAllLibraryViews()
		{
			RefreshAllLibraryViewsCore();
			RefreshOpenPlaylistViews();
		}

		// Un son a pu disparaitre (fichier supprime / deplace) : la playlist ouverte masque ce dont le fichier n'existe plus.
		// L'id du son reste dans la playlist : s'il revient, il reapparait.
		private void RefreshOpenPlaylistViews()
		{
			try
			{
				object? content = ContentFrame?.Content;
				if (content is PlaylistDetailPage pdp) pdp.RefreshMissingTracks();
				else if (content is PlaylistsPage pp) pp.RefreshOpenPlaylist();
			}
			catch { }
		}

		private void RefreshAllLibraryViewsCore()
		{
			_libraryPageInstance?.SetTracks(_library);
			_albumsPageInstance?.LoadData(_library);
			_artistsPageInstance?.LoadData(_library);
			_genresPageInstance?.LoadData(_library);
			_foldersPageInstance?.LoadData(_library);
			_statisticsPageInstance?.LoadData(_library);
		}

		private async Task LoadLibraryFromCacheAsync()
		{
			await App.Cache.InitializeAsync();
			_library = await App.Cache.LoadAllTracksAsync();
			RestoreManualQueue();
			RefreshAllLibraryViews();
			App.FolderWatcher?.Start();
			FetchMissingCoversInBackgroundAsync(_library.ToList());
			_ = BackgroundRescanAsync().ContinueWith((Task _) => AutoAnalyzeLibraryIfNeeded(), TaskScheduler.Default);
		}

		private async Task FetchMissingCoversInBackgroundAsync(List<Track> tracks)
		{
			if (_isFetchingCovers)
			{
				return;
			}
			_isFetchingCovers = true;
			try
			{
				List<Track> missing = tracks.Where((Track t) => string.IsNullOrEmpty(t.CoverArtPath)).ToList();
				List<Track> stillMissing = new List<Track>();
				// Regroupe les tracks par album (même clé stable que la recherche web plus bas) afin
				// de n'extraire/écrire l'image embarquée qu'une seule fois par album, au lieu d'un
				// fichier JPEG quasi-identique par track (ex. 430 fichiers pour 29 albums).
				List<IGrouping<string, Track>> embeddedGroups = missing.GroupBy(delegate (Track t)
				{
					string a = t.Artist ?? "";
					string b = t.Album ?? "";
					if (b.ToLowerInvariant().Contains("inconnu") || b.ToLowerInvariant().Contains("unknown")) b = "";
					if (a.ToLowerInvariant().Contains("inconnu") || a.ToLowerInvariant().Contains("unknown")) a = "";
					// Un "single" n'est pas un album : jamais de pochette partagee entre ces sons.
					if (Resona.Services.CoverArtService.IsSingleAlbum(b)) return t.Id;
					return (!string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)) ? (a + "|" + b) : t.Id;
				}).ToList();
				foreach (IGrouping<string, Track> group in embeddedGroups)
				{
					Track firstTrack = group.First();
					if (App.Settings.Current.ShowAllCovers)
					{
						// Option "Afficher toutes les covers" : chaque son prend SA pochette integree (fichier deduplique par contenu : des images identiques
						// partagent un seul fichier, donc une seule copie en memoire). Un son sans pochette propre reprend celle d'un son du meme album.
						List<Track> withoutOwn = new List<Track>();
						foreach (Track own in group)
						{
							// Lecture des fichiers et ecritures en base hors du fil de l'interface : apres un vidage des covers, toute la bibliotheque
							// peut repasser ici des le lancement (sinon ecran noir et interface figee pendant plusieurs secondes).
							byte[] ownBytes = await Task.Run(() => App.Scanner.ExtractEmbeddedCover(own.FilePath));
							string ownPath = null;
							if (ownBytes != null && ownBytes.Length != 0)
							{
								ownPath = await App.CoverArt.SaveEmbeddedCoverAsync(Resona.Services.CoverArtService.GetEmbeddedCoverKey(own.Artist, own.Album, own.Id, ownBytes), ownBytes);
							}
							if (ownPath != null)
							{
								own.CoverArtPath = ownPath;
								await Task.Run(() => App.Cache.UpdateTrackAsync(own));
							}
							else
							{
								withoutOwn.Add(own);
							}
						}
						if (withoutOwn.Count > 0)
						{
							string siblingCover = group.Select((Track g) => g.CoverArtPath).FirstOrDefault((string p) => !string.IsNullOrEmpty(p));
							foreach (Track w in withoutOwn)
							{
								if (siblingCover != null)
								{
									w.CoverArtPath = siblingCover;
									await Task.Run(() => App.Cache.UpdateTrackAsync(w));
								}
								else
								{
									stillMissing.Add(w);
								}
							}
						}
						continue;
					}
					byte[] embedded = await Task.Run(() => App.Scanner.ExtractEmbeddedCover(firstTrack.FilePath));
					string localPath = null;
					if (embedded != null && embedded.Length != 0)
					{
						localPath = await App.CoverArt.SaveEmbeddedCoverAsync(Resona.Services.CoverArtService.GetEmbeddedCoverKey(firstTrack.Artist, firstTrack.Album, firstTrack.Id, embedded), embedded);
					}
					if (localPath != null)
					{
						foreach (Track track in group)
						{
							track.CoverArtPath = localPath;
							await Task.Run(() => App.Cache.UpdateTrackAsync(track));
						}
						continue;
					}
					// Pas de cover embarquée sur le premier track du groupe : on retente sur les
					// autres tracks du même album (des tags ID3 incohérents entre pistes existent),
					// sinon tout le groupe part en recherche web plus bas.
					bool found = false;
					foreach (Track track in group.Skip(1))
					{
						byte[] embedded2 = await Task.Run(() => App.Scanner.ExtractEmbeddedCover(track.FilePath));
						if (embedded2 != null && embedded2.Length != 0)
						{
							string localPath2 = await App.CoverArt.SaveEmbeddedCoverAsync(Resona.Services.CoverArtService.GetEmbeddedCoverKey(firstTrack.Artist, firstTrack.Album, firstTrack.Id, embedded2), embedded2);
							if (localPath2 != null)
							{
								found = true;
								foreach (Track t2 in group)
								{
									t2.CoverArtPath = localPath2;
									await Task.Run(() => App.Cache.UpdateTrackAsync(t2));
								}
								break;
							}
						}
					}
					if (!found)
					{
						stillMissing.AddRange(group);
					}
				}
				if (!App.Settings.Current.AutoFetchMissingCovers)
				{
					return;
				}
				List<IGrouping<string, Track>> grouped = stillMissing.Where((Track t) => !_failedCoverSearches.Contains(t.Id)).GroupBy(delegate(Track t)
				{
					string text = t.Artist ?? "";
					string text2 = t.Album ?? "";
					if (text2.ToLowerInvariant().Contains("inconnu") || text2.ToLowerInvariant().Contains("unknown"))
					{
						text2 = "";
					}
					if (text.ToLowerInvariant().Contains("inconnu") || text.ToLowerInvariant().Contains("unknown"))
					{
						text = "";
					}
					if (Resona.Services.CoverArtService.IsSingleAlbum(text2)) return t.Id;
					return (!string.IsNullOrEmpty(text2) && !string.IsNullOrEmpty(text)) ? (text + "|" + text2) : t.Id;
				}).ToList();
				foreach (IGrouping<string, Track> group in grouped)
				{
					if (!App.Settings.Current.AutoFetchMissingCovers)
					{
						break;
					}
					Track firstTrack = group.First();
					if (string.IsNullOrWhiteSpace(firstTrack.Artist) && string.IsNullOrWhiteSpace(firstTrack.Album) && string.IsNullOrWhiteSpace(firstTrack.Title))
					{
						continue;
					}
					string path = await App.CoverArt.FindAndCacheCoverAsync(firstTrack.Id, firstTrack.Artist, firstTrack.Album, firstTrack.Title);
					if (path != null)
					{
						foreach (Track track2 in group)
						{
							track2.CoverArtPath = path;
							await Task.Run(() => App.Cache.UpdateTrackAsync(track2));
						}
						((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
						{
							if (_currentIndex >= 0 && group.Any((Track t) => t.Id == _library[_currentIndex].Id))
							{
								SetPlayerCover(path);
							}
						});
					}
					else
					{
						foreach (Track track3 in group)
						{
							_failedCoverSearches.Add(track3.Id);
						}
					}
					await Task.Delay(800);
				}
			}
			catch
			{
			}
			finally
			{
				_isFetchingCovers = false;
			}
		}

		public void FetchCoversForTracks(List<Track> tracks)
		{
			FetchMissingCoversInBackgroundAsync(tracks);
		}

		public void TriggerLibraryRescan()
		{
			RunRescanAsync();
		}

		public void RefreshSettingsFolders()
		{
			SettingsPageInstance?.RefreshFoldersList();
		}

		public void MarkPathDirty(string filePath)
		{
			if (!string.IsNullOrWhiteSpace(filePath))
			{
				lock (_dirtyLock)
				{
					_dirtyPaths.Add(filePath);
				}
			}
		}

		private async Task RunRescanAsync()
		{
			if (_scanInProgress)
			{
				_rescanPending = true;
				return;
			}
			_scanInProgress = true;
			_rescanPending = false;
			App.FolderWatcher?.Pause();
			try
			{
				await BackgroundRescanAsync();
				AutoAnalyzeLibraryIfNeeded();
			}
			finally
			{
				_scanInProgress = false;
				App.FolderWatcher?.Resume();
				if (_rescanPending)
				{
					RunRescanAsync();
				}
			}
		}

		private async Task BackgroundRescanAsync()
		{
			await App.Cache.InitializeAsync();
			HashSet<string> knownPaths = await App.Cache.GetCachedFilePathsAsync();
			foreach (Track t in _library)
			{
				knownPaths.Add(t.FilePath);
			}
			List<string> folders = App.Settings.Current.MusicFolders.ToList();
			if (folders.Count == 0)
			{
				return;
			}
			string dlFolder = App.Settings.Current.DownloadFolder;
			if (!string.IsNullOrWhiteSpace(dlFolder) && Directory.Exists(dlFolder) && !folders.Contains<string>(dlFolder, StringComparer.OrdinalIgnoreCase))
			{
				folders.Add(dlFolder);
			}
			bool scanStarted = false;
			List<Track> allNew = new List<Track>();
			HashSet<string> allCurrentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			string coverDir = AppPaths.CoversDir;
			Directory.CreateDirectory(coverDir);
			DispatcherQueueHandler val = default(DispatcherQueueHandler);
			await Task.Run(delegate
			{
				try
				{
				int num = 0;
				foreach (string item in folders)
				{
					IEnumerable<string> files;
					try
					{
						files = App.Scanner.EnumerateAudioFiles(item).ToList();
					}
					catch (Exception)
					{
						continue;
					}
					foreach (string item2 in files)
					{
						if (!scanStarted)
						{
							scanStarted = true;
							DispatcherQueue dispatcherQueue = ((Window)this).DispatcherQueue;
							DispatcherQueueHandler obj = val;
							if (obj == null)
							{
								DispatcherQueueHandler val2 = delegate
								{
									StartScanAnimation();
								};
								DispatcherQueueHandler val3 = val2;
								val = val2;
								obj = val3;
							}
							dispatcherQueue.TryEnqueue(obj);
						}
						allCurrentPaths.Add(item2);
						bool flag;
						lock (_dirtyLock)
						{
							flag = _dirtyPaths.Remove(item2);
						}
						if (!knownPaths.Contains(item2) || flag)
						{
							knownPaths.Add(item2);
							Track track = null;
							try
							{
								track = App.Scanner.ExtractMetadata(item2, out byte[] embeddedCoverBytes2);
								if (track != null && embeddedCoverBytes2 != null && embeddedCoverBytes2.Length != 0)
								{
                                    string cacheKey = Resona.Services.CoverArtService.GetEmbeddedCoverKey(track.AlbumArtist != string.Empty ? track.AlbumArtist : track.Artist, track.Album, track.Id, embeddedCoverBytes2);
									string text = Path.Combine(coverDir, cacheKey + ".jpg");
									if (!System.IO.File.Exists(text))
                                    {
                                        File.WriteAllBytes(text, embeddedCoverBytes2);
                                    }
									track.CoverArtPath = text;
								}
							}
							catch (Exception)
							{
								track = null;
							}
							if (track != null)
							{
								allNew.Add(track);
								num++;
								if (num % 50 == 0)
								{
									GC.Collect();
								}
							}
						}
					}
				}
				}
				catch (Exception)
				{
				}
			});
			List<string> deletedPaths = knownPaths.Where((string p) => !allCurrentPaths.Contains(p)).ToList();
			List<Track> deletedTracks = _library.Where((Track track) => deletedPaths.Contains<string>(track.FilePath, StringComparer.OrdinalIgnoreCase)).ToList();
			DispatcherQueueHandler val4 = default(DispatcherQueueHandler);
			try
			{
				await Task.Run(async delegate
				{
					int count = 0;
					foreach (Track track in allNew)
					{
						try
						{
							await App.Cache.UpsertTrackAsync(track);
						}
						catch (Exception)
						{
						}
						count++;
						if (count % 50 == 0)
						{
							GC.Collect();
						}
					}
				});
			}
			catch (Exception)
			{
			}
			finally
			{
				if (scanStarted)
				{
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						StopScanAnimation();
					});
				}
			}
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				bool flag = false;
				if (deletedTracks.Count > 0)
				{
					_library.RemoveAll((Track track2) => deletedPaths.Contains<string>(track2.FilePath, StringComparer.OrdinalIgnoreCase));
					flag = true;
				}
				if (allNew.Count > 0)
				{
					HashSet<string> hashSet = new HashSet<string>(_library.Select((Track track2) => track2.FilePath), StringComparer.OrdinalIgnoreCase);
					List<Track> list = new List<Track>();
					foreach (Track track in allNew)
					{
						if (hashSet.Contains(track.FilePath))
						{
							int num = _library.FindIndex((Track track2) => string.Equals(track2.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase));
							if (num >= 0)
							{
								_library[num] = track;
								flag = true;
							}
						}
						else
						{
							list.Add(track);
						}
					}
					if (list.Count > 0)
					{
						_library.AddRange(list);
						flag = true;
						FetchMissingCoversInBackgroundAsync(list.ToList());
					}
				}
				if (flag)
				{
					DispatcherQueue dispatcherQueue2 = ((Window)this).DispatcherQueue;
					DispatcherQueueHandler obj2 = val4;
					if (obj2 == null)
					{
						DispatcherQueueHandler val5 = delegate
						{
							HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
							_library = _library.Where((Track track2) => seen.Add(track2.FilePath)).ToList();
							_libraryPageInstance?.SetTracks(_library);
							_albumsPageInstance?.LoadData(_library);
							_artistsPageInstance?.LoadData(_library);
							_genresPageInstance?.LoadData(_library);
							_foldersPageInstance?.LoadData(_library);
						};
						DispatcherQueueHandler val3 = val5;
						val4 = val5;
						obj2 = val3;
					}
					dispatcherQueue2.TryEnqueue((DispatcherQueuePriority)(-10), obj2);
				}
			});
		}

		private int _activeScanCount;

		public void StartScanAnimation()
		{
			_activeScanCount++;
			if (_scanStoryboard != null)
			{
				return;
			}
			((UIElement)ScanProgressRow).Visibility = Visibility.Visible;
			double value = ((Window)this).AppWindow.Size.Width + 160;
			Storyboard val = new Storyboard
			{
				RepeatBehavior = RepeatBehavior.Forever
			};
			DoubleAnimation val2 = new DoubleAnimation
			{
				From = -160.0,
				To = value,
				Duration = TimeSpan.FromMilliseconds(1600.0),
				EasingFunction = (EasingFunctionBase)new SineEase
				{
					EasingMode = EasingMode.EaseInOut
				}
			};
			Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)ScanAnimTranslate);
			Storyboard.SetTargetProperty((Timeline)(object)val2, "X");
			val.Children.Add((Timeline)(object)val2);
			val.Begin();
			_scanStoryboard = val;
		}

		public void StopScanAnimation()
		{
			_activeScanCount--;
			if (_activeScanCount > 0)
			{
				return;
			}
			_activeScanCount = 0;
			Storyboard? scanStoryboard = _scanStoryboard;
			if (scanStoryboard != null)
			{
				scanStoryboard.Stop();
			}
			_scanStoryboard = null;
			((UIElement)ScanProgressRow).Visibility = Visibility.Collapsed;
		}

		private string SanitizeUnknown(string input)
		{
			if (string.IsNullOrWhiteSpace(input))
			{
				return "";
			}
			string text = input.ToLowerInvariant();
			if (text.Contains("inconnu") || text.Contains("unknown"))
			{
				return "";
			}
			return input;
		}

		private async Task FindMissingCoverAsync(Track track)
		{
			string sArtist = SanitizeUnknown(track.Artist);
			string sAlbum = SanitizeUnknown(track.Album);
			string sTitle = SanitizeUnknown(track.Title);
			if (string.IsNullOrEmpty(sArtist) && string.IsNullOrEmpty(sAlbum) && string.IsNullOrEmpty(sTitle))
			{
				return;
			}
			string path = await App.CoverArt.FindAndCacheCoverAsync(track.Id, sArtist, sAlbum, track.Title, track.FilePath);
			if (path == null)
			{
				return;
			}
			track.CoverArtPath = path;
			// Son ouvert depuis Windows : pas dans la bibliotheque, donc rien a enregistrer dans le cache.
			if (!track.IsExternal)
			{
				await App.Cache.UpdateTrackAsync(track);
			}
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				// On compare avec le son en cours de lecture (et non avec _library[_currentIndex]) : un son externe n'est pas dans la bibliotheque (_currentIndex = -1).
				if (_nowPlayingId == track.Id)
				{
					SetPlayerCover(path);
				}
			});
			UpdatePlayerBarColorAsync(track);
		}
	}
