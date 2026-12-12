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

	// Menu d'un son : actions, suppression, favoris, egaliseur rapide, playlists.
	public sealed partial class MainWindow
	{
		

		public void RefreshPlaylistsPage()
		{
			_playlistsPageInstance?.RefreshAsync();
		}

		public MenuFlyout BuildTrackMenu(Track track, List<Track>? trackList = null, List<Track>? selectedTracks = null)
		{
			MenuFlyout val = new MenuFlyout();
			if (selectedTracks != null && selectedTracks.Count > 1 && selectedTracks.Contains(track))
			{
				MenuFlyoutItem item = new MenuFlyoutItem
				{
					Text = $"{(Strings.Current.IsFr ? "Sélection de" : "Selection of")} {selectedTracks.Count} {(Strings.Current.IsFr ? "titres" : "tracks")}",
					IsEnabled = false
				};
				val.Items.Add((MenuFlyoutItemBase)item);
				val.Items.Add((MenuFlyoutItemBase)new MenuFlyoutSeparator());
				MenuFlyoutItem val2 = new MenuFlyoutItem
				{
					Text = Strings.Current.CS_Ajouterlafiledatten,
					Icon = (IconElement)new FontIcon
					{
						Glyph = "\ue81e"
					}
				};
				val2.Click += (RoutedEventHandler)delegate
				{
					foreach (Track selectedTrack in selectedTracks)
					{
						AddToQueue(selectedTrack);
					}
				};
				val.Items.Add((MenuFlyoutItemBase)val2);
				MenuFlyoutSubItem val3 = new MenuFlyoutSubItem
				{
					Text = Strings.Current.CS_Ajouteruneplaylist,
					Icon = (IconElement)new FontIcon
					{
						Glyph = "\ue90b"
					}
				};
				val.Items.Add((MenuFlyoutItemBase)val3);
				LoadPlaylistSubItemsAsync(val3, selectedTracks);
				MenuFlyoutItem favMulti = new MenuFlyoutItem
				{
					Text = Strings.Current.CS_AddToFavorites,
					Icon = (IconElement)new FontIcon { Glyph = "\ue006" }
				};
				favMulti.Click += (RoutedEventHandler)async delegate
				{
					try
					{
						var playlists = await App.Cache.LoadAllPlaylistsAsync();
						var favorites = playlists.FirstOrDefault(p => p.Id == Playlist.FavoritesId)
							?? new Playlist { Id = Playlist.FavoritesId, Name = Strings.Current.IsFr ? "Favoris" : "Favorites", IsSystem = true };
						bool modified = false;
						foreach (Track selectedTrack in selectedTracks)
						{
							if (!favorites.TrackIds.Contains(selectedTrack.Id))
							{
								favorites.TrackIds.Add(selectedTrack.Id);
								modified = true;
							}
						}
						if (modified)
						{
							favorites.DateModified = DateTime.UtcNow;
							await App.Cache.UpsertPlaylistAsync(favorites);
							_playlistsPageInstance?.RefreshAsync();
							if (selectedTracks.Any(t => t.Id == App.NowPlayingId))
							{
								UpdateNowPlayingFavoriteIconVisual(true);
							}
						}
					}
					catch { }
				};
				val.Items.Add((MenuFlyoutItemBase)favMulti);
				val.Items.Add((MenuFlyoutItemBase)new MenuFlyoutSeparator());
				MenuFlyoutItem val4 = new MenuFlyoutItem
				{
					Text = Strings.Current.CS_Delete,
					Icon = (IconElement)new FontIcon
					{
						Glyph = "\ue74d"
					},
					Foreground = (Brush)new SolidColorBrush(Colors.IndianRed)
				};
				val4.Click += (RoutedEventHandler)async delegate
				{
					await ShowDeleteTracksDialogAsync(selectedTracks);
				};
				val.Items.Add((MenuFlyoutItemBase)val4);
				return val;
			}
			MenuFlyoutItem val5 = new MenuFlyoutItem
			{
				Text = Strings.Current.CS_Play,
				Icon = (IconElement)new FontIcon
				{
					Glyph = "\ue768"
				}
			};
			val5.Click += (RoutedEventHandler)delegate
			{
				PlayTrack(track, trackList ?? _library);
			};
			val.Items.Add((MenuFlyoutItemBase)val5);
			MenuFlyoutItem val6 = new MenuFlyoutItem
			{
				Text = Strings.Current.CS_Ajouterlafiledatten,
				Icon = (IconElement)new FontIcon
				{
					Glyph = "\ue81e"
				}
			};
			val6.Click += (RoutedEventHandler)delegate
			{
				AddToQueue(track);
			};
			val.Items.Add((MenuFlyoutItemBase)val6);
			MenuFlyoutSubItem val7 = new MenuFlyoutSubItem
			{
				Text = Strings.Current.CS_Ajouteruneplaylist,
				Icon = (IconElement)new FontIcon
				{
					Glyph = "\ue90b"
				}
			};
			val.Items.Add((MenuFlyoutItemBase)val7);
			LoadPlaylistSubItemsAsync(val7, new List<Track> { track });
			MenuFlyoutItem favSingle = new MenuFlyoutItem();
			favSingle.Click += (RoutedEventHandler)async delegate
			{
				await ToggleFavoriteAsync(track);
			};
			PopulateFavoriteMenuItemAsync(favSingle, track.Id);
			val.Items.Add((MenuFlyoutItemBase)favSingle);
			MenuFlyoutItem val8 = new MenuFlyoutItem
			{
				Text = "Autotag",
				Icon = (IconElement)new FontIcon
				{
					Glyph = "\ue943"
				}
			};
			val8.Click += (RoutedEventHandler)delegate
			{
				ShowAutoTagDialogAsync(track);
			};
			val.Items.Add((MenuFlyoutItemBase)val8);
			// Mode Discovery : artistes similaires (Deezer), voir MainWindow.Discovery.cs
			MenuFlyoutItem similarArtistsItem = new MenuFlyoutItem
			{
				Text = Strings.Current.IsFr ? "Artistes similaires" : "Similar artists",
				Icon = (IconElement)new FontIcon
				{
					Glyph = "\ue716"
				}
			};
			similarArtistsItem.Click += (RoutedEventHandler)async delegate
			{
				await ShowSimilarArtistsAsync(track);
			};
			val.Items.Add((MenuFlyoutItemBase)similarArtistsItem);
			val.Items.Add((MenuFlyoutItemBase)new MenuFlyoutSeparator());
			MenuFlyoutItem val9 = new MenuFlyoutItem
			{
				Text = Strings.Current.CS_Delete,
				Icon = (IconElement)new FontIcon
				{
					Glyph = "\ue74d"
				},
				Foreground = (Brush)new SolidColorBrush(Colors.IndianRed)
			};
			val9.Click += (RoutedEventHandler)async delegate
			{
				await ShowDeleteTracksDialogAsync(new List<Track> { track });
			};
			val.Items.Add((MenuFlyoutItemBase)val9);
			// Propriétés : infos techniques du fichier (voir MainWindow.TrackProperties.cs), tout en bas du menu (hors multi-sélection)
			AddTogetherReactionsMenu(val, track);
			MenuFlyoutItem propertiesItem = new MenuFlyoutItem
			{
				Text = Strings.Current.IsFr ? "Propriétés" : "Properties",
				Icon = (IconElement)new FontIcon
				{
					Glyph = "\ue946"
				}
			};
			propertiesItem.Click += (RoutedEventHandler)async delegate
			{
				await ShowTrackPropertiesAsync(track);
			};
			val.Items.Add((MenuFlyoutItemBase)propertiesItem);
			return val;
		}

		// Ajoute les fichiers à la liste d'exclusion pour qu'ils ne réapparaissent pas au prochain scan
		private static async Task AddToExclusionListAsync(IEnumerable<Track> tracks)
		{
			List<string> list = new List<string>(App.Settings.Current.ExcludedFilePaths ?? new List<string>());
			foreach (Track t in tracks)
			{
				if (!string.IsNullOrEmpty(t.FilePath) && !list.Contains(t.FilePath, StringComparer.OrdinalIgnoreCase))
				{
					list.Add(t.FilePath);
				}
			}
			App.Settings.Current.ExcludedFilePaths = list;
			await App.Settings.SaveAsync();
		}

		// Supprime un fichier en reessayant un moment : le moteur audio peut mettre un instant a liberer le son qui vient d'etre arrete (fondu enchaine...).
		private static async Task<bool> TryDeleteFileAsync(string? path)
		{
			if (string.IsNullOrEmpty(path))
			{
				return true;
			}
			App.AudioEngine.ReleaseFile(path);   // libere le lecteur de prechauffage ouvert au survol de la ligne (il bloquait la suppression)
			for (int attempt = 0; attempt < 10; attempt++)
			{
				try
				{
					if (!File.Exists(path))
					{
						return true;
					}
					File.SetAttributes(path, System.IO.FileAttributes.Normal);   // un fichier en lecture seule refuserait la suppression
					File.Delete(path);
					if (!File.Exists(path))
					{
						return true;
					}
				}
				catch (Exception ex)
				{
					LogService.Write("Delete", $"Echec suppression (essai {attempt + 1}) : {ex.GetType().Name} - {ex.Message} | {path}");
					if (attempt == 2)
					{
						// Filet de securite : force la fermeture d'un eventuel lecteur oublie (finaliseur de FileStream).
						GC.Collect();
						GC.WaitForPendingFinalizers();
					}
				}
				await Task.Delay(250);
			}
			return !File.Exists(path);
		}

		public async Task ShowDeleteTracksDialogAsync(List<Track> tracks)
		{
			if (tracks == null || tracks.Count == 0)
			{
				return;
			}
			bool isMulti = tracks.Count > 1;
			string title = (isMulti ? Strings.Current.CS_DeleteTracksTitle : Strings.Current.CS_DeleteTrackTitle);
			string body = (isMulti ? string.Format(Strings.Current.CS_DeleteTracksBody, tracks.Count) : Strings.Current.CS_DeleteTrackBody);
			Button removeBtn = new Button
			{
				Content = Strings.Current.CS_RemoveFromApp,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				Margin = new Thickness(0.0, 0.0, 0.0, 8.0)
			};
			Button deleteBtn = new Button
			{
				Content = Strings.Current.CS_DeleteFilePermanently,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				Margin = new Thickness(0.0, 0.0, 0.0, 8.0),
				Background = (Brush)new SolidColorBrush(Color.FromArgb((byte)40, (byte)220, (byte)50, (byte)50)),
				Foreground = (Brush)new SolidColorBrush(Colors.IndianRed)
			};
			Button cancelBtn = new Button
			{
				Content = Strings.Current.CS_Annuler,
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			StackPanel panel = new StackPanel
			{
				Spacing = 4.0
			};
			((Panel)panel).Children.Add((UIElement)new TextBlock
			{
				Text = body,
				TextWrapping = TextWrapping.Wrap,
				Margin = new Thickness(0.0, 0.0, 0.0, 16.0)
			});
			((Panel)panel).Children.Add((UIElement)removeBtn);
			((Panel)panel).Children.Add((UIElement)deleteBtn);
			((Panel)panel).Children.Add((UIElement)cancelBtn);
			ContentDialog dialog = new ContentDialog
			{
				Title = title,
				Content = panel,
				XamlRoot = ((UIElement)ContentFrame).XamlRoot
			};
			DispatcherQueueHandler val = default(DispatcherQueueHandler);
			((ButtonBase)removeBtn).Click += (RoutedEventHandler)async delegate
			{
				dialog.Hide();
				await AddToExclusionListAsync(tracks);
				bool wasPlaying = false;
				foreach (Track track in tracks)
				{
					await App.Cache.DeleteTrackAsync(track.Id);
					_library.Remove(track);
					if (App.NowPlayingId == track.Id)
					{
						wasPlaying = true;
					}
				}
				if (wasPlaying)
				{
					if ((int)App.AudioEngine.State == 1)
					{
						DispatcherQueue dispatcherQueue = ((Window)this).DispatcherQueue;
						DispatcherQueueHandler obj = val;
						if (obj == null)
						{
							DispatcherQueueHandler val2 = delegate
							{
								NextButton_Click(null, null);
							};
							DispatcherQueueHandler val3 = val2;
							val = val2;
							obj = val3;
						}
						dispatcherQueue.TryEnqueue(obj);
					}
					else
					{
						App.AudioEngine.Stop();
						App.NowPlayingId = null;
					}
				}
				_libraryPageInstance?.SetTracks(_library);
			};
			((ButtonBase)deleteBtn).Click += (RoutedEventHandler)async delegate
			{
				dialog.Hide();
				bool wasPlaying = false;
				foreach (Track track in tracks)
				{
					await App.Cache.DeleteTrackAsync(track.Id);
					_library.Remove(track);
					if (App.NowPlayingId == track.Id)
					{
						wasPlaying = true;
					}
				}
				if (wasPlaying)
				{
					// On coupe le moteur TOUT DE SUITE (et non via le passage au son suivant, qui peut lancer un fondu enchaine : l'ancien lecteur
					// resterait ouvert pendant tout le fondu et bloquerait la suppression du fichier).
					bool wasActivelyPlaying = (int)App.AudioEngine.State == 1;
					App.AudioEngine.Stop();
					if (wasActivelyPlaying)
					{
						DispatcherQueue dispatcherQueue = ((Window)this).DispatcherQueue;
						DispatcherQueueHandler obj2 = val;
						if (obj2 == null)
						{
							DispatcherQueueHandler val2 = delegate
							{
								NextButton_Click(null, null);
							};
							DispatcherQueueHandler val3 = val2;
							val = val2;
							obj2 = val3;
						}
						dispatcherQueue.TryEnqueue(obj2);
					}
					else
					{
						App.AudioEngine.Stop();
						App.NowPlayingId = null;
					}
				}
				_libraryPageInstance?.SetTracks(_library);
				// Les fichiers ne sont supprimes qu'APRES avoir relache le son en cours : un fichier en lecture est verrouille par le moteur audio, File.Delete
				// echouait (en silence) et le son revenait au prochain scan de la bibliotheque.
				List<Track> notDeleted = new List<Track>();
				foreach (Track toDelete in tracks)
				{
					if (!await TryDeleteFileAsync(toDelete.FilePath))
					{
						notDeleted.Add(toDelete);
					}
				}
				foreach (Track released in tracks)
				{
					App.AudioEngine.UnreleaseFile(released.FilePath);
				}
				if (notDeleted.Count > 0)
				{
					// Fichier impossible a supprimer (vraiment utilise par un autre programme, acces refuse...) : on previent seulement l'utilisateur, sans rien exclure de la bibliotheque.
					string names = string.Join("\n", notDeleted.Take(5).Select((Track t) => t.FilePath));
					await new ContentDialog
					{
						Title = Strings.Current.IsFr ? "Suppression impossible" : "Could not delete",
						CenterCloseButton = true,
						Content = new TextBlock
						{
							Text = (Strings.Current.IsFr
								? $"{notDeleted.Count} fichier(s) n'ont pas pu \u00eatre supprim\u00e9s (utilis\u00e9s par un autre programme ou acc\u00e8s refus\u00e9) :\n\n"
								: $"{notDeleted.Count} file(s) could not be deleted (in use by another program or access denied):\n\n") + names,
							TextWrapping = TextWrapping.Wrap
						},
						CloseButtonText = "OK",
						XamlRoot = ((UIElement)ContentFrame).XamlRoot
					}.ShowAsync();
				}
			};
			((ButtonBase)cancelBtn).Click += (RoutedEventHandler)delegate
			{
				dialog.Hide();
			};
			await dialog.ShowAsync();
		}

		// --------------------------------------------------------------
		//  Favoris (playlist systeme protegee)
		// --------------------------------------------------------------

		public async Task<HashSet<string>> GetFavoriteTrackIdsAsync()
		{
			try
			{
				var playlists = await App.Cache.LoadAllPlaylistsAsync();
				var favorites = playlists.FirstOrDefault(p => p.Id == Playlist.FavoritesId);
				return favorites != null ? new HashSet<string>(favorites.TrackIds) : new HashSet<string>();
			}
			catch { return new HashSet<string>(); }
		}

		public async Task<bool> IsFavoriteAsync(string trackId)
		{
			if (string.IsNullOrEmpty(trackId)) return false;
			try
			{
				var playlists = await App.Cache.LoadAllPlaylistsAsync();
				var favorites = playlists.FirstOrDefault(p => p.Id == Playlist.FavoritesId);
				return favorites != null && favorites.TrackIds.Contains(trackId);
			}
			catch { return false; }
		}

		public async Task<bool> ToggleFavoriteAsync(Track track)
		{
			if (track == null) return false;
			try
			{
				var playlists = await App.Cache.LoadAllPlaylistsAsync();
				var favorites = playlists.FirstOrDefault(p => p.Id == Playlist.FavoritesId);
				if (favorites == null)
				{
					// Filet de securite : la playlist systeme est normalement deja creee par
					// LibraryCacheService.InitializeAsync, mais on la recree si besoin.
					favorites = new Playlist { Id = Playlist.FavoritesId, Name = Strings.Current.IsFr ? "Favoris" : "Favorites", IsSystem = true };
				}
				bool nowFavorite;
				if (favorites.TrackIds.Contains(track.Id))
				{
					favorites.TrackIds.Remove(track.Id);
					nowFavorite = false;
				}
				else
				{
					favorites.TrackIds.Add(track.Id);
					nowFavorite = true;
				}
				favorites.DateModified = DateTime.UtcNow;
				await App.Cache.UpsertPlaylistAsync(favorites);
				// Synchronise l'etat sur toutes les instances du son (listes, file d'attente...) pour que le coeur
				// des listes se mette a jour aussi quand on bascule depuis le player.
				track.IsFavorite = nowFavorite;
				foreach (Track libTrack in _library)
				{
					if (libTrack.Id == track.Id) libTrack.IsFavorite = nowFavorite;
				}
				_playlistsPageInstance?.RefreshAsync();
				if (App.NowPlayingId == track.Id)
				{
					UpdateNowPlayingFavoriteIconVisual(nowFavorite);
				}
				return nowFavorite;
			}
			catch { return false; }
		}

		private void UpdateNowPlayingFavoriteIconVisual(bool isFavorite)
		{
			bool isSolidBackdrop = App.Settings.Current.Backdrop == AppBackdropStyle.Solid;
			bool isBlackTheme = isSolidBackdrop && App.Settings.Current.ThemePresetIndex == 7;
			bool isWhiteTheme = isSolidBackdrop && App.Settings.Current.ThemePresetIndex == 8;
			
			var glyph = isFavorite ? "\ue00b" : "\ue006";
			Brush brush;
			if (isFavorite)
			{
				if (_isMiniPlayerMode || _isNowPlayingModeActive) brush = new SolidColorBrush(BrightenIfNeeded(_lastComputedAvgColor));
				else if (isBlackTheme) brush = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
				else if (isWhiteTheme) brush = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
				else brush = (Brush)Application.Current.Resources["AppAccentBrush"];
			}
			else
			{
				if (_isMiniPlayerMode || _isNowPlayingModeActive) brush = new SolidColorBrush(Colors.White);
				else brush = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
			}

			if (NowPlayingFavoriteIcon != null)
			{
				NowPlayingFavoriteIcon.Glyph = glyph;
				((IconElement)NowPlayingFavoriteIcon).Foreground = brush;
			}
			if (MiniNowPlayingFavoriteIcon != null)
			{
				// Le mini lecteur a toujours un fond sombre : ne jamais lui appliquer le brush du theme normal
				// (sinon contour noir au demarrage tant que le favori n'a pas ete toggle).
				MiniNowPlayingFavoriteIcon.Glyph = glyph;
				((IconElement)MiniNowPlayingFavoriteIcon).Foreground = isFavorite
					? new SolidColorBrush(BrightenIfNeeded(_lastComputedAvgColor))
					: new SolidColorBrush(Colors.White);
			}
			
			// Si on est en mode grande cover, on rappelle UpdatePlayerButtonsColor
			// pour qu'il force le cœur vide à prendre la couleur de la pochette (val2)
			// au lieu de rester blanc.
			if (!isFavorite && (_isNowPlayingModeActive || _isMiniPlayerMode))
			{
				UpdatePlayerButtonsColor();
			}
		}

		private async Task UpdateNowPlayingFavoriteIconAsync(string trackId)
		{
			bool isFavorite = await IsFavoriteAsync(trackId);
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				UpdateNowPlayingFavoriteIconVisual(isFavorite);
			});
		}

		private async void NowPlayingFavoriteButton_Click(object sender, RoutedEventArgs e)
		{
			Track track = _library.FirstOrDefault((Track t) => t.Id == App.NowPlayingId) ?? _library.FirstOrDefault((Track t) => string.Equals(t.FilePath, App.NowPlayingFilePath, StringComparison.OrdinalIgnoreCase));
			if (track != null)
			{
				await ToggleFavoriteAsync(track);
			}
		}

		// Remplit apres coup le texte/icone d'un MenuFlyoutItem "Ajouter/Retirer des favoris"
		// selon l'etat actuel (necessite une requete async, donc pas disponible au moment de
		// la construction synchrone du menu).
		private async void PopulateFavoriteMenuItemAsync(MenuFlyoutItem item, string trackId)
		{
			bool isFavorite = await IsFavoriteAsync(trackId);
			item.Text = isFavorite ? Strings.Current.CS_RemoveFromFavorites : Strings.Current.CS_AddToFavorites;
			item.Icon = (IconElement)new FontIcon { Glyph = isFavorite ? "\ue00b" : "\ue006" };
		}

		// --------------------------------------------------------------
		//  Presets d'egaliseur : flyout rapide depuis la PlayerBar
		// --------------------------------------------------------------

		private void EqualizerQuickButton_Click(object sender, RoutedEventArgs e)
		{
			MenuFlyout flyout = new MenuFlyout();
			MenuFlyoutItem header = new MenuFlyoutItem
			{
				Text = Strings.Current.CS_EqualizerPresetsTitle,
				IsEnabled = false
			};
			// Thème blanc uni + lecteur en thème sombre (grande cover / mini lecteur) : les couleurs de texte globales
			// sont sombres, on force du blanc pour le titre (désactivé) et les presets.
			bool darkFlyout = IsWhiteSolidTheme() && ((FrameworkElement)EqualizerQuickButton).ActualTheme == ElementTheme.Dark;
			SolidColorBrush flyoutWhite = new SolidColorBrush(Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
			SolidColorBrush flyoutHover = new SolidColorBrush(Color.FromArgb((byte)25, byte.MaxValue, byte.MaxValue, byte.MaxValue));
			if (darkFlyout)
			{
				header.Resources["MenuFlyoutItemForegroundDisabled"] = flyoutWhite;
				header.Foreground = flyoutWhite;
			}
			flyout.Items.Add((MenuFlyoutItemBase)header);
			flyout.Items.Add((MenuFlyoutItemBase)new MenuFlyoutSeparator());
			var eqCur = App.Settings.Current;
			var eqActive = eqCur.EqualizerEnabled ? Resona.Models.EqualizerPresets.FindMatch(eqCur.EqualizerBands) : null;
			if (eqCur.EqualizerEnabled && eqActive == null)
			{
				// Reglages differents de tous les presets : ligne "Personnalise" cochee (ouvre l'egaliseur complet).
				ToggleMenuFlyoutItem customItem = new ToggleMenuFlyoutItem { Text = Strings.Current.IsFr ? "Personnalisé" : "Custom", IsChecked = true };
				if (darkFlyout) ApplyDarkToggleItemResources(customItem, flyoutWhite, flyoutHover);
				customItem.Click += (RoutedEventHandler)delegate
				{
					NavigateToSidebarItem(null, true);
				};
				flyout.Items.Add((MenuFlyoutItemBase)customItem);
				flyout.Items.Add((MenuFlyoutItemBase)new MenuFlyoutSeparator());
			}
			foreach (var preset in Resona.Models.EqualizerPresets.All)
			{
				var presetBands = preset.Bands;
				ToggleMenuFlyoutItem item = new ToggleMenuFlyoutItem { Text = preset.Name, IsChecked = ReferenceEquals(eqActive, preset) };
				if (darkFlyout)
				{
					item.Foreground = flyoutWhite;
					item.Resources["MenuFlyoutItemForeground"] = flyoutWhite;
					item.Resources["MenuFlyoutItemForegroundPointerOver"] = flyoutWhite;
					item.Resources["MenuFlyoutItemForegroundPressed"] = flyoutWhite;
					item.Resources["MenuFlyoutItemBackgroundPointerOver"] = flyoutHover;
					item.Resources["MenuFlyoutItemBackgroundPressed"] = flyoutHover;
					ApplyDarkToggleItemResources(item, flyoutWhite, flyoutHover);
				}
				item.Click += (RoutedEventHandler)delegate
				{
					ApplyEqualizerPresetQuick((double[])presetBands.Clone());
				};
				flyout.Items.Add((MenuFlyoutItemBase)item);
			}
			flyout.Items.Add((MenuFlyoutItemBase)new MenuFlyoutSeparator());
			MenuFlyoutItem openFull = new MenuFlyoutItem
			{
				Text = Strings.Current.CS_OpenFullEqualizer,
				Icon = (IconElement)new FontIcon { Glyph = "\ue713" }
			};
			if (darkFlyout)
			{
				openFull.Foreground = flyoutWhite;
				((FontIcon)openFull.Icon).Foreground = flyoutWhite;
				openFull.Resources["MenuFlyoutItemForeground"] = flyoutWhite;
				openFull.Resources["MenuFlyoutItemForegroundPointerOver"] = flyoutWhite;
				openFull.Resources["MenuFlyoutItemForegroundPressed"] = flyoutWhite;
				openFull.Resources["MenuFlyoutItemBackgroundPointerOver"] = flyoutHover;
				openFull.Resources["MenuFlyoutItemBackgroundPressed"] = flyoutHover;
			}
			openFull.Click += (RoutedEventHandler)delegate
			{
				NavigateToSidebarItem(null, true);
			};
			flyout.Items.Add((MenuFlyoutItemBase)openFull);
			flyout.ShowAt((FrameworkElement)EqualizerQuickButton);
		}

		private static void ApplyDarkToggleItemResources(ToggleMenuFlyoutItem t, Brush white, Brush hover)
		{
			t.Foreground = white;
			foreach (string k in new[] { "ToggleMenuFlyoutItemForeground", "ToggleMenuFlyoutItemForegroundPointerOver", "ToggleMenuFlyoutItemForegroundPressed",
				"ToggleMenuFlyoutItemCheckGlyphForeground", "ToggleMenuFlyoutItemCheckGlyphForegroundPointerOver", "ToggleMenuFlyoutItemCheckGlyphForegroundPressed" })
				t.Resources[k] = white;
			t.Resources["ToggleMenuFlyoutItemBackgroundPointerOver"] = hover;
			t.Resources["ToggleMenuFlyoutItemBackgroundPressed"] = hover;
		}

		private void ApplyEqualizerPresetQuick(double[] newBands)
		{
			App.Settings.Current.EqualizerBands = newBands;
			if (!App.Settings.Current.EqualizerEnabled)
			{
				App.Settings.Current.EqualizerEnabled = true;
				App.AudioEngine?.SetEqualizerEnabled(true);
			}
			App.Settings.SaveAsync();
			for (int i = 0; i < 10; i++)
			{
				App.AudioEngine?.SetEqualizerBand(i, (float)newBands[i]);
			}
			// SettingsPageInstance est instanciee de facon permanente en XAML (pas a la
			// demande) : si l'utilisateur a deja ouvert les Parametres, son UI (switch +
			// sliders) doit refleter le preset choisi depuis le lecteur.
			SettingsPageInstance?.RefreshEqualizerUI();
		}

		private async Task LoadPlaylistSubItemsAsync(MenuFlyoutSubItem parent, List<Track> tracksToAdd)
		{
			try
			{
				foreach (Playlist pl in await App.Cache.LoadAllPlaylistsAsync())
				{
					// La playlist systeme (Favoris) n'apparait pas dans les ajouts de playlists
					// classiques : le bouton coeur dedie sert deja a cet usage.
					if (pl.IsSystem) continue;
					MenuFlyoutItem item = new MenuFlyoutItem
					{
						Text = pl.Name
					};
					Playlist captured = pl;
					item.Click += (RoutedEventHandler)async delegate
					{
						bool modified = false;
						foreach (Track track in tracksToAdd)
						{
							if (!captured.TrackIds.Contains(track.Id))
							{
								captured.TrackIds.Add(track.Id);
								modified = true;
							}
						}
						if (modified)
						{
							captured.DateModified = DateTime.UtcNow;
							await App.Cache.UpsertPlaylistAsync(captured);
							_playlistsPageInstance?.RefreshAsync();
						}
					};
					parent.Items.Add((MenuFlyoutItemBase)item);
				}
				if (parent.Items.Count == 0)
				{
					parent.Items.Add((MenuFlyoutItemBase)new MenuFlyoutItem
					{
						Text = "Aucune playlist",
						IsEnabled = false
					});
				}
			}
			catch
			{
			}
		}

		private static StackPanel MakeField(string label, FrameworkElement input)
		{
			FontIcon val = new FontIcon
			{
				Glyph = "\ue8f1",
				FontSize = 10.0,
				Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
				Margin = new Thickness(0.0, 0.0, 4.0, 0.0)
			};
			TextBlock val2 = new TextBlock
			{
				Text = label,
				FontSize = 11.0,
				Opacity = 0.7,
				Foreground = (Brush)Application.Current.Resources["AppControlForegroundBrush"]
			};
			StackPanel val3 = new StackPanel
			{
				Orientation = Orientation.Horizontal
			};
			((Panel)val3).Children.Add((UIElement)val);
			((Panel)val3).Children.Add((UIElement)val2);
			StackPanel val4 = val3;
			StackPanel val5 = new StackPanel();
			((Panel)val5).Children.Add((UIElement)val4);
			((Panel)val5).Children.Add((UIElement)input);
			val5.Spacing = 2.0;
			return val5;
		}

		private void NowPlayingCoverBorder_RightTapped(object sender, RightTappedRoutedEventArgs e)
		{
			Track track = _library.FirstOrDefault((Track t) => t.Id == App.NowPlayingId) ?? _library.FirstOrDefault((Track t) => string.Equals(t.FilePath, App.NowPlayingFilePath, StringComparison.OrdinalIgnoreCase));
			if (track != null)
			{
				e.Handled = true;
				MenuFlyout val = BuildTrackMenu(track, _library);
				val.ShowAt((UIElement)NowPlayingCoverBorder, e.GetPosition((UIElement)NowPlayingCoverBorder));
			}
		}

		private void NowPlayingInfo_RightTapped(object sender, RightTappedRoutedEventArgs e)
		{
			Track track = _library.FirstOrDefault((Track t) => t.Id == App.NowPlayingId) ?? _library.FirstOrDefault((Track t) => string.Equals(t.FilePath, App.NowPlayingFilePath, StringComparison.OrdinalIgnoreCase));
			if (track != null)
			{
				e.Handled = true;
				MenuFlyout val = BuildTrackMenu(track, _library);
				val.ShowAt((UIElement)NowPlayingCoverBorder, e.GetPosition((UIElement)NowPlayingCoverBorder));
			}
		}

		// Clic droit sur la grosse cover centrale : meme menu que sur la pochette du lecteur.
		private void AttachCenterCoverMenu()
		{
			((UIElement)NowPlayingCenterCoverBorder).RightTapped += (s, e) => ShowCenterCoverMenu(e);
		}

		private void ShowCenterCoverMenu(RightTappedRoutedEventArgs e)
		{
			UIElement anchor = (UIElement)NowPlayingCenterCoverBorder;
			Track track = _library.FirstOrDefault((Track t) => t.Id == App.NowPlayingId) ?? _library.FirstOrDefault((Track t) => string.Equals(t.FilePath, App.NowPlayingFilePath, StringComparison.OrdinalIgnoreCase));
			MenuFlyout menu;
			if (track != null)
			{
				menu = BuildTrackMenu(track, _library);   // en ecoute a deux, le sous-menu Reactions est inclus
			}
			else
			{
				// Son de l'ami (absent de ma bibliotheque) : telechargement et reactions uniquement.
				if (!_togetherActive || _nowPlayingTrack == null) return;
				menu = new MenuFlyout();
				AddTogetherReactionsMenu(menu, _nowPlayingTrack);
			}
			if (menu.Items.Count == 0) return;
			e.Handled = true;
			menu.ShowAt(anchor, e.GetPosition(anchor));
		}

		private void NowPlayingTitle_Click(object sender, RoutedEventArgs e)
		{
			Track infoTrack = GetCurrentTrackForUi();
			if (infoTrack != null)
			{
				ShowTrackInfo(infoTrack);
			}
		}
	}
