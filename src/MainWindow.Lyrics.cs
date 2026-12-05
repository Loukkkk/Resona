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

	// Paroles : chargement, affichage synchronise et decalage.
	public sealed partial class MainWindow
	{
		private async Task FindMissingLyricsAsync(Track track)
		{
			// Paroles choisies a la main : elles priment sur tout (local, cache, recherche automatique).
			// (Son de l'ami en "Ecoute a deux" : pas de fichier chez moi, donc ni paroles choisies ni paroles locales.)
			bool hasFile = !string.IsNullOrEmpty(track.FilePath);
			bool persistTrack = !track.IsExternal && !track.Id.StartsWith(TogetherIdPrefix, StringComparison.Ordinal);
			if (hasFile && Resona.Services.LyricsOverrideService.TryGet(track.FilePath, out var picked))
			{
				track.Lyrics = picked.Lyrics;
				track.LyricsSynced = picked.Synced;
				((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
				{
					LoadLyricsAsync(track.Lyrics, track.LyricsSynced);
				});
				return;
			}

			// Paroles locales d'abord (tags embarqués, sidecar .lrc/.txt, sous-dossier Lyrics) :
			// Priorité absolue aux paroles locales, qu'elles soient synchronisées ou non.
			// Aucun appel réseau n'est effectué si des paroles existent déjà localement.
			var local = hasFile ? await Task.Run(() => Resona.Services.LocalLyricsService.FindLocalLyrics(track.FilePath)) : null;
			if (local != null && !string.IsNullOrWhiteSpace(local.Text) && Resona.Services.LyricsService.HasActualLyrics(local.Text))
			{
				string localCleaned = App.Lyrics.SanitizeLyricsText(local.Text, track.Artist, track.Title);
				track.Lyrics = string.IsNullOrWhiteSpace(localCleaned) ? local.Text : localCleaned;
				track.LyricsSynced = local.IsSynced;
				if (persistTrack) { await App.Cache.UpdateLyricsAsync(track); }
				((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
				{
					LoadLyricsAsync(track.Lyrics, track.LyricsSynced);
				});
				return;
			}

			string sArtist = SanitizeUnknown(track.Artist);
			string sTitle = SanitizeUnknown(track.Title);
			string sAlbum = SanitizeUnknown(track.Album);
			if (string.IsNullOrEmpty(sArtist) && string.IsNullOrEmpty(sTitle))
			{
				((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
				{
					ShowPlainLyrics(Strings.Current.IsFr ? "Paroles introuvables." : "Lyrics not found.");
				});
				return;
			}
			CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10.0));
			Task<LyricsResult> lyricsTask = App.Lyrics.SearchAsync(sArtist, sTitle, sAlbum, track.Duration);
			Task<AutoTagResult?> autoTagTask = hasFile ? AutoTagService.LookupAsync(sArtist, sTitle, track.Duration, track.FilePath) : Task.FromResult<AutoTagResult?>(null);
			LyricsResult result = new LyricsResult();
			try
			{
				result = await lyricsTask.WaitAsync(cts.Token);
			}
			catch
			{
				result = new LyricsResult();
			}
			AutoTagResult autoTag = null;
			try
			{
				autoTag = await autoTagTask.WaitAsync(cts.Token);
			}
			catch
			{
			}
			// Le tag deduit n'est utilise pour relancer la recherche que s'il est fiable : sinon on cherchait les paroles
			// d'un morceau different (cas typique : morceaux instrumentaux au titre generique).
			if (!result.Found && autoTag != null && autoTag.Score >= 0.75)
			{
				string altArtist = autoTag.Artist ?? track.Artist;
				string altTitle = autoTag.Title ?? track.Title;
				cts = new CancellationTokenSource(TimeSpan.FromSeconds(8.0));
				try
				{
					result = await App.Lyrics.SearchAsync(altArtist, altTitle, autoTag.Album ?? track.Album, track.Duration).WaitAsync(cts.Token);
				}
				catch
				{
				}
				if (!result.Found && autoTag.Album != null)
				{
					cts = new CancellationTokenSource(TimeSpan.FromSeconds(8.0));
					try
					{
						result = await App.Lyrics.SearchAsync(altArtist, altTitle, autoTag.Album, track.Duration).WaitAsync(cts.Token);
					}
					catch
					{
					}
				}
			}
			// Paroles saisies ou choisies a la main pendant la recherche : elles priment sur ce resultat tardif.
				if ((hasFile && Resona.Services.LyricsOverrideService.TryGet(track.FilePath, out _)) || _lyricsEditedThisSession.Contains(track.Id))
				{
					return;
				}
				bool validResult = result.Found && Resona.Services.LyricsService.HasActualLyrics(result.SyncedLyrics ?? result.PlainLyrics);
			track.Lyrics = (validResult ? (result.SyncedLyrics ?? result.PlainLyrics) : null);
			track.LyricsSynced = validResult && result.SyncedLyrics != null;
			if (validResult)
			{
				if (persistTrack) { await App.Cache.UpdateLyricsAsync(track); }
			}
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				if (_nowPlayingId == track.Id)
				{
					if (validResult)
					{
						LoadLyricsAsync(track.Lyrics, track.LyricsSynced);
					}
					else
					{
						ShowPlainLyrics(Strings.Current.IsFr ? "Aucune parole trouvée pour ce morceau." : "No lyrics found for this track.");
					}
				}
			});
		}

		public void ApplyLyricsButtonVisibility()
		{
			bool lyricsEnabled = App.Settings.Current.LyricsEnabled;
			bool enableUpNextPanel = App.Settings.Current.EnableUpNextPanel;
			var lyricsVis = lyricsEnabled ? Visibility.Visible : Visibility.Collapsed;
			var upNextVis = enableUpNextPanel ? Visibility.Visible : Visibility.Collapsed;

			((UIElement)LyricsButton).Visibility = lyricsVis;
			if (MiniLyricsButton != null) ((UIElement)MiniLyricsButton).Visibility = lyricsVis;
			
			((UIElement)UpNextToggleBtn).Visibility = upNextVis;
			if (MiniUpNextToggleBtn != null) ((UIElement)MiniUpNextToggleBtn).Visibility = upNextVis;
			
			UpdateVolumeSliderWidth();
			UpdatePlaybackControlsCentering();
			if (!lyricsEnabled)
			{
				CloseLyricsOverlay();
			}
		}

		public void RefreshLyrics()
		{
			Track track = ((_nowPlayingTrack != null && _nowPlayingTrack.Id == App.NowPlayingId) ? _nowPlayingTrack : null) ?? _library.FirstOrDefault(t => t.Id == App.NowPlayingId) ?? _library.FirstOrDefault(t => string.Equals(t.FilePath, App.NowPlayingFilePath, StringComparison.OrdinalIgnoreCase));
			if (track != null && !string.IsNullOrEmpty(track.Lyrics))
			{
				LoadLyricsAsync(track.Lyrics, track.LyricsSynced);
			}
		}

		private async void LoadLyricsAsync(string lyrics, bool isSynced)
		{
			_lrcLines.Clear();
			_lrcCurrentIndex = -1;
			_lrcHeaderOffset = TimeSpan.Zero;
			_displayedLyricsRaw = Resona.Services.LyricsService.HasActualLyrics(lyrics) ? lyrics : null;
			_displayedLyricsSynced = isSynced;
			_lyricsStatusKind = LyricsStatus.None;
			if (!Resona.Services.LyricsService.HasActualLyrics(lyrics))
			{
				ShowPlainLyrics(Strings.Current.IsFr ? "Aucune parole trouvée pour ce morceau." : "No lyrics found for this track.");
				return;
			}
			if (isSynced)
			{
				Track? currentTrack = (_currentIndex >= 0 && _currentIndex < _library.Count) ? _library[_currentIndex] : _nowPlayingTrack;
				bool isTrackAsian = false;
				if (currentTrack != null)
				{
					string meta = (currentTrack.Artist ?? "") + " " + (currentTrack.Title ?? "");
					isTrackAsian = System.Text.RegularExpressions.Regex.IsMatch(meta, @"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}\p{IsHangulSyllables}]");
				}

				List<LrcLine> rawLines = new List<LrcLine>();
				string[] array = lyrics.Split('\n');
				TimeSpan maxTimeSeen = TimeSpan.Zero;
				var timeTagRegex = new System.Text.RegularExpressions.Regex(@"\[(\d{1,2}:\d{2}(?:[.:]\d{1,3})?)\]");
				var offsetTagRegex = new System.Text.RegularExpressions.Regex(@"^\[offset:\s*([+-]?\d+)\s*\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
				var creditRegex = new System.Text.RegularExpressions.Regex(
					@"^(作词|作曲|编曲|制作|监制|混音|母带|吉他|贝斯|鼓|键盘|和声|录音|发行|企划|统筹|文案|OP|SP|T_T|BY)\s*[:：]|^(作词|作曲|编曲|制作人|written by|composed by|lyrics by|produced by)\b",
					System.Text.RegularExpressions.RegexOptions.IgnoreCase);

				foreach (string rawLine in array)
				{
					string line = rawLine.Trim();
					if (line.Length < 7 || line[0] != '[')
					{
						continue;
					}

					var offsetMatch = offsetTagRegex.Match(line);
					if (offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out int headerMs))
					{
						_lrcHeaderOffset = TimeSpan.FromMilliseconds(headerMs);
						continue;
					}

					var matches = timeTagRegex.Matches(line);
					if (matches.Count == 0) continue;

					int lastTagEnd = matches[matches.Count - 1].Index + matches[matches.Count - 1].Length;
					string text = (lastTagEnd < line.Length) ? line.Substring(lastTagEnd).Trim() : string.Empty;

					if (string.IsNullOrWhiteSpace(text)) continue;

					bool isResetDetected = false;
					foreach (System.Text.RegularExpressions.Match m in matches)
					{
						string timePart = m.Groups[1].Value;
						if (TryParseLrcTime(timePart, out var ts))
						{
							// Détection de saut temporel en arrière : flux secondaire de traduction bilingue en fin de fichier
							if (maxTimeSeen > TimeSpan.FromSeconds(20.0) && ts < maxTimeSeen - TimeSpan.FromSeconds(15.0))
							{
								isResetDetected = true;
								break;
							}

							if (ts > maxTimeSeen)
							{
								maxTimeSeen = ts;
							}

							// Ignorer les crédits introductifs au tout début (< 8s)
							if (ts.TotalSeconds < 8.0 && creditRegex.IsMatch(text))
							{
								continue;
							}

							rawLines.Add(new LrcLine(ts, text));
						}
					}

					if (isResetDetected)
					{
						break;
					}
				}

				rawLines.Sort((LrcLine a, LrcLine b) => a.Time.CompareTo(b.Time));

				// Déduplication des timestamps identiques ou quasi-identiques (paroles bilingues entrelacées)
				List<LrcLine> cleanLines = new List<LrcLine>();
				foreach (var line in rawLines)
				{
					if (cleanLines.Count == 0)
					{
						cleanLines.Add(line);
						continue;
					}

					var prev = cleanLines[cleanLines.Count - 1];
					bool isSameTimestamp = Math.Abs((line.Time - prev.Time).TotalSeconds) < 0.25;

					if (isSameTimestamp)
					{
						bool prevHasCjk = System.Text.RegularExpressions.Regex.IsMatch(prev.Text, @"\p{IsCJKUnifiedIdeographs}");
						bool currHasCjk = System.Text.RegularExpressions.Regex.IsMatch(line.Text, @"\p{IsCJKUnifiedIdeographs}");

						if (!isTrackAsian)
						{
							if (prevHasCjk && !currHasCjk)
							{
								cleanLines[cleanLines.Count - 1] = line;
							}
							// Si la précédente est occidentale et l'actuelle est CJK, on ignore l'actuelle
						}
					}
					else
					{
						cleanLines.Add(line);
					}
				}
				rawLines = cleanLines;

				if (App.Settings.Current.TranslateLyricsEnabled)
				{
					string combined = string.Join(" \n ", rawLines.Select((LrcLine l) => l.Text));
					string[] translatedLines = (await LyricsTranslatorService.TranslateTextAsync(combined)).Split(new string[2] { " \n ", "\n" }, StringSplitOptions.None);
					for (int i2 = 0; i2 < rawLines.Count && i2 < translatedLines.Length; i2++)
					{
						string orig = rawLines[i2].Text;
						string trans = translatedLines[i2].Trim();
						_lrcLines.Add(new LrcLine(rawLines[i2].Time, (string.IsNullOrWhiteSpace(trans) || orig == trans) ? orig : (orig + "\n\u2014 " + trans)));
					}
				}
				else
				{
					_lrcLines.AddRange(rawLines);
				}
				if (_lrcLines.Count > 0)
				{
					ShowSyncedLyricsUI();
				}
				else
				{
					ShowPlainLyrics(lyrics);
				}
				UpdatePlayerButtonsColor();
				return;
			}
			if (App.Settings.Current.TranslateLyricsEnabled)
			{
				string translated = await LyricsTranslatorService.TranslateTextAsync(lyrics);
				string[] origLines = lyrics.Split('\n');
				string[] transLines = translated.Split('\n');
				StringBuilder sb = new StringBuilder();
				for (int i3 = 0; i3 < origLines.Length; i3++)
				{
					string orig2 = origLines[i3].TrimEnd();
					string trans2 = ((i3 < transLines.Length) ? transLines[i3].TrimEnd() : "");
					if (string.IsNullOrWhiteSpace(orig2))
					{
						sb.AppendLine();
					}
					else
					{
						sb.AppendLine((string.IsNullOrWhiteSpace(trans2) || orig2 == trans2) ? orig2 : (orig2 + "\n\u2014 " + trans2));
					}
				}
				lyrics = sb.ToString();
			}
			ShowPlainLyrics(lyrics);
		}

		private static bool TryParseLrcTime(string s, out TimeSpan result)
		{
			result = TimeSpan.Zero;
			int num = s.IndexOf(':');
			if (num < 0)
			{
				return false;
			}
			if (!int.TryParse(s.Substring(0, num), out var result2))
			{
				return false;
			}
			string s2 = s.Substring(num + 1).Replace(':', '.');
			if (!double.TryParse(s2, NumberStyles.Float, CultureInfo.InvariantCulture, out var result3))
			{
				return false;
			}
			result = TimeSpan.FromSeconds((double)(result2 * 60) + result3);
			return true;
		}

		private void EnsureLyricsOverlayCreated()
		{
			if (_lyricsOverlay != (Grid)null)
			{
				return;
			}
			Border val = new Border
			{
				Background = (Brush)new SolidColorBrush(Color.FromArgb((byte)246, (byte)9, (byte)9, (byte)13)),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch
			};
			_lyricsTrackTitle = new TextBlock
			{
				FontSize = 13.0,
				FontWeight = FontWeights.SemiBold,
				Opacity = 0.5,
				TextTrimming = TextTrimming.CharacterEllipsis,
				MaxLines = 1,
				HorizontalAlignment = HorizontalAlignment.Center,
				Margin = new Thickness(0.0, 0.0, 0.0, 2.0)
			};
			_lyricsTrackArtist = new TextBlock
			{
				FontSize = 11.0,
				Opacity = 0.3,
				TextTrimming = TextTrimming.CharacterEllipsis,
				MaxLines = 1,
				HorizontalAlignment = HorizontalAlignment.Center
			};
			_lyricsLinePrev = new TextBlock
			{
				FontSize = 17.0,
				Opacity = 0.22,
				TextWrapping = TextWrapping.Wrap,
				TextAlignment = TextAlignment.Center,
				HorizontalAlignment = HorizontalAlignment.Center,
				MaxWidth = 540.0,
				Margin = new Thickness(0.0, 0.0, 0.0, 18.0),
				IsHitTestVisible = false
			};
			_lyricsLineCurrent = new TextBlock
			{
				FontSize = 28.0,
				FontWeight = FontWeights.Bold,
				TextWrapping = TextWrapping.Wrap,
				TextAlignment = TextAlignment.Center,
				HorizontalAlignment = HorizontalAlignment.Center,
				MaxWidth = 540.0,
				Margin = new Thickness(0.0, 0.0, 0.0, 18.0),
				Foreground = (Brush)Application.Current.Resources["AppAccentBrush"],
				IsHitTestVisible = false
			};
			_lyricsLineNext = new TextBlock
			{
				FontSize = 17.0,
				Opacity = 0.22,
				TextWrapping = TextWrapping.Wrap,
				TextAlignment = TextAlignment.Center,
				HorizontalAlignment = HorizontalAlignment.Center,
				MaxWidth = 540.0,
				IsHitTestVisible = false
			};
			_lyricsSyncedPanel = new StackPanel
			{
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
				MaxWidth = 620.0,
				Padding = new Thickness(32.0, 0.0, 32.0, 0.0),
				Visibility = Visibility.Visible
			};
			((Panel)_lyricsSyncedPanel).Children.Add((UIElement)_lyricsLinePrev);
			((Panel)_lyricsSyncedPanel).Children.Add((UIElement)_lyricsLineCurrent);
			((Panel)_lyricsSyncedPanel).Children.Add((UIElement)_lyricsLineNext);
			_lyricsPlainText = new TextBlock
			{
				TextWrapping = TextWrapping.Wrap,
				FontSize = 16.0,
				LineHeight = 28.0,
				TextAlignment = TextAlignment.Center,
				Opacity = 0.75,
				HorizontalAlignment = HorizontalAlignment.Center,
				MaxWidth = 540.0,
				IsHitTestVisible = false
			};
			_lyricsGoogleBtn = new HyperlinkButton
			{
				Content = "Chercher sur Google",
				HorizontalAlignment = HorizontalAlignment.Center,
				Margin = new Thickness(0.0, 16.0, 0.0, 0.0),
				Visibility = Visibility.Collapsed
			};
			((ButtonBase)_lyricsGoogleBtn).Click += (RoutedEventHandler)delegate
			{
				if (_currentIndex >= 0 && _currentIndex < _library.Count)
				{
					Track track = _library[_currentIndex];
					Windows.System.Launcher.LaunchUriAsync(new Uri("https://www.google.com/search?q=" + Uri.EscapeDataString(track.Artist + " " + track.Title + (Strings.Current.IsFr ? " paroles" : " lyrics"))));
				}
			};
			_lyricsPlainContentPanel = new StackPanel
			{
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Top
			};
			((Panel)_lyricsPlainContentPanel).Children.Add((UIElement)_lyricsPlainText);
			((Panel)_lyricsPlainContentPanel).Children.Add((UIElement)_lyricsGoogleBtn);
			_lyricsPlainScroll = new ScrollViewer
			{
				Content = _lyricsPlainContentPanel,
				Padding = new Thickness(32.0, 24.0, 32.0, 24.0),
				// Le texte s'arrete au-dessus de la barre du bas (decalage + bouton de choix des paroles) au lieu de passer dessous.
				Margin = new Thickness(0.0, 0.0, 0.0, 84.0),
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				VerticalScrollMode = ScrollMode.Enabled,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
				HorizontalScrollMode = ScrollMode.Disabled,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
				Background = (Brush)new SolidColorBrush(Microsoft.UI.Colors.Transparent),
				Visibility = Visibility.Collapsed,
				IsHitTestVisible = true
			};
			StackPanel val3 = new StackPanel
			{
				HorizontalAlignment = HorizontalAlignment.Center,
				Margin = new Thickness(0.0, 32.0, 0.0, 12.0)
			};
			((Panel)val3).Children.Add((UIElement)_lyricsTrackTitle);
			((Panel)val3).Children.Add((UIElement)_lyricsTrackArtist);
			Grid val4 = new Grid
			{
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch
			};
			((Panel)val4).Children.Add((UIElement)_lyricsSyncedPanel);
			((Panel)val4).Children.Add((UIElement)_lyricsPlainScroll);

			_lyricsOffsetBar = new Border
			{
				Background = (Brush)new SolidColorBrush(Color.FromArgb((byte)200, (byte)22, (byte)22, (byte)28)),
				BorderBrush = (Brush)new SolidColorBrush(Color.FromArgb((byte)45, (byte)255, (byte)255, (byte)255)),
				BorderThickness = new Thickness(1.0),
				CornerRadius = new CornerRadius(18.0),
				Padding = new Thickness(10.0, 5.0, 10.0, 5.0),
				VerticalAlignment = VerticalAlignment.Center,
				Visibility = Visibility.Collapsed,
				IsHitTestVisible = true
			};
			((UIElement)_lyricsOffsetBar).Tapped += (TappedEventHandler)delegate(object s, TappedRoutedEventArgs e) { e.Handled = true; };
			((UIElement)_lyricsOffsetBar).PointerPressed += (PointerEventHandler)delegate(object s, PointerRoutedEventArgs e) { e.Handled = true; };

			StackPanel offsetStack = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 6.0,
				VerticalAlignment = VerticalAlignment.Center
			};

			FontIcon syncIcon = new FontIcon
			{
				Glyph = "\uE823",
				FontSize = 12.0,
				Opacity = 0.45,
				VerticalAlignment = VerticalAlignment.Center,
				Margin = new Thickness(2.0, 0.0, 4.0, 0.0)
			};

			Button btnMinus = new Button
			{
				Content = "− 0.5s",
				FontSize = 11.0,
				Padding = new Thickness(8.0, 2.0, 8.0, 2.0),
				CornerRadius = new CornerRadius(10.0),
				Background = (Brush)new SolidColorBrush(Color.FromArgb((byte)30, (byte)255, (byte)255, (byte)255)),
				BorderThickness = new Thickness(0.0),
				VerticalAlignment = VerticalAlignment.Center
			};
			((UIElement)btnMinus).Tapped += (TappedEventHandler)delegate(object s, TappedRoutedEventArgs e) { e.Handled = true; };
			((UIElement)btnMinus).PointerPressed += (PointerEventHandler)delegate(object s, PointerRoutedEventArgs e) { e.Handled = true; };
			((ButtonBase)btnMinus).Click += (RoutedEventHandler)delegate { AdjustLyricsOffset(0.5); }; // − : paroles plus tot (valeur interne positive)
			ToolTipService.SetToolTip((DependencyObject)(object)btnMinus, Strings.Current.IsFr ? "Avancer les paroles (-0.5s) [Touche : [ ou -]" : "Show lyrics earlier (-0.5s) [Key: [ or -]");

			_lyricsOffsetText = new TextBlock
			{
				Text = "0.0s",
				FontSize = 12.0,
				FontWeight = FontWeights.SemiBold,
				Opacity = 0.55,
				VerticalAlignment = VerticalAlignment.Center,
				MinWidth = 42.0,
				TextAlignment = TextAlignment.Center
			};

			Button btnPlus = new Button
			{
				Content = "+ 0.5s",
				FontSize = 11.0,
				Padding = new Thickness(8.0, 2.0, 8.0, 2.0),
				CornerRadius = new CornerRadius(10.0),
				Background = (Brush)new SolidColorBrush(Color.FromArgb((byte)30, (byte)255, (byte)255, (byte)255)),
				BorderThickness = new Thickness(0.0),
				VerticalAlignment = VerticalAlignment.Center
			};
			((UIElement)btnPlus).Tapped += (TappedEventHandler)delegate(object s, TappedRoutedEventArgs e) { e.Handled = true; };
			((UIElement)btnPlus).PointerPressed += (PointerEventHandler)delegate(object s, PointerRoutedEventArgs e) { e.Handled = true; };
			((ButtonBase)btnPlus).Click += (RoutedEventHandler)delegate { AdjustLyricsOffset(-0.5); }; // + : paroles plus tard (valeur interne negative)
			ToolTipService.SetToolTip((DependencyObject)(object)btnPlus, Strings.Current.IsFr ? "Retarder les paroles (+0.5s) [Touche : ] ou +]" : "Show lyrics later (+0.5s) [Key: ] or +]");

			_lyricsOffsetResetBtn = new Button
			{
				Content = "↺",
				FontSize = 12.0,
				Padding = new Thickness(6.0, 2.0, 6.0, 2.0),
				CornerRadius = new CornerRadius(10.0),
				Background = (Brush)new SolidColorBrush(Microsoft.UI.Colors.Transparent),
				BorderThickness = new Thickness(0.0),
				VerticalAlignment = VerticalAlignment.Center,
				Opacity = 0.6,
				Visibility = Visibility.Collapsed
			};
			((UIElement)_lyricsOffsetResetBtn).Tapped += (TappedEventHandler)delegate(object s, TappedRoutedEventArgs e) { e.Handled = true; };
			((UIElement)_lyricsOffsetResetBtn).PointerPressed += (PointerEventHandler)delegate(object s, PointerRoutedEventArgs e) { e.Handled = true; };
			((ButtonBase)_lyricsOffsetResetBtn).Click += (RoutedEventHandler)delegate { ResetLyricsOffset(); };
			ToolTipService.SetToolTip((DependencyObject)(object)_lyricsOffsetResetBtn, Strings.Current.IsFr ? "Réinitialiser le décalage (0s)" : "Reset sync offset (0s)");

			((Panel)offsetStack).Children.Add((UIElement)syncIcon);
			((Panel)offsetStack).Children.Add((UIElement)btnMinus);
			((Panel)offsetStack).Children.Add((UIElement)_lyricsOffsetText);
			((Panel)offsetStack).Children.Add((UIElement)btnPlus);
			((Panel)offsetStack).Children.Add((UIElement)_lyricsOffsetResetBtn);
			_lyricsOffsetBar.Child = (UIElement)offsetStack;

			// Barre du bas, centree : reglage du decalage de synchro + bouton de choix des paroles (toujours visible,
			// meme quand la barre de decalage est masquee pour des paroles non synchronisees).
			StackPanel lyricsBottomBar = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 8.0,
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Bottom,
				Margin = new Thickness(0.0, 0.0, 0.0, 36.0)
			};
			lyricsBottomBar.Children.Add((UIElement)_lyricsOffsetBar);
			_lyricsPickerBtn = CreateLyricsPickerButton();
			lyricsBottomBar.Children.Add((UIElement)_lyricsPickerBtn);
			_lyricsEditBtn = CreateLyricsEditButton();
			lyricsBottomBar.Children.Add((UIElement)_lyricsEditBtn);
			((Panel)val4).Children.Add((UIElement)lyricsBottomBar);
			Grid val5 = new Grid
			{
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch
			};
			val5.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			val5.RowDefinitions.Add(new RowDefinition
			{
				Height = new GridLength(1.0, GridUnitType.Star)
			});
			Grid.SetRow((FrameworkElement)val3, 0);
			Grid.SetRow((FrameworkElement)val4, 1);
			((Panel)val5).Children.Add((UIElement)val3);
			((Panel)val5).Children.Add((UIElement)val4);
			_lyricsOverlay = new Grid
			{
				Visibility = Visibility.Collapsed,
				Opacity = 0.0
			};
			Grid.SetRow((FrameworkElement)_lyricsOverlay, 0);
			Grid.SetRowSpan((FrameworkElement)_lyricsOverlay, 3);
			Canvas.SetZIndex((UIElement)_lyricsOverlay, 1003);
			((UIElement)_lyricsOverlay).Tapped += (TappedEventHandler)delegate
			{
				CloseLyricsOverlay();
			};
			((Panel)_lyricsOverlay).Children.Add((UIElement)val);
			((Panel)_lyricsOverlay).Children.Add((UIElement)val5);
			((Panel)RootGrid).Children.Add((UIElement)_lyricsOverlay);
			HookLyricsOverlayLanguage();
		}

		private void ShowSyncedLyricsUI()
		{
			EnsureLyricsOverlayCreated();
			if (_lyricsPlainScroll != (ScrollViewer)null)
			{
				((UIElement)_lyricsPlainScroll).Visibility = Visibility.Collapsed;
			}
			if (_lyricsSyncedPanel != (StackPanel)null)
			{
				((UIElement)_lyricsSyncedPanel).Visibility = Visibility.Visible;
			}
			if (_lyricsOffsetBar != (Border)null)
			{
				((UIElement)_lyricsOffsetBar).Visibility = Visibility.Visible;
				UpdateLyricsOffsetUI();
			}
			UpdateSyncedLyricsDisplay(-1);
		}

		private void ShowPlainLyrics(string text)
		{
			_lyricsStatusKind = DetectLyricsStatus(text);
			ShowPlainLyricsCore(text);
		}

		private void ShowPlainLyricsCore(string text)
		{
			EnsureLyricsOverlayCreated();
			if (_lyricsOffsetBar != (Border)null)
			{
				((UIElement)_lyricsOffsetBar).Visibility = Visibility.Collapsed;
			}
			if (_lyricsPlainText != (TextBlock)null)
			{
				_lyricsPlainText.Text = text;
			}
			if (_lyricsPlainContentPanel != (StackPanel)null)
			{
				_lyricsPlainContentPanel.VerticalAlignment = (text.Contains('\n')) ? VerticalAlignment.Top : VerticalAlignment.Center;
			}
			if (_lyricsLinePrev != (TextBlock)null)
			{
				_lyricsLinePrev.Text = "";
			}
			if (_lyricsLineCurrent != (TextBlock)null)
			{
				_lyricsLineCurrent.Text = "";
			}
			if (_lyricsLineNext != (TextBlock)null)
			{
				_lyricsLineNext.Text = "";
			}
			if (_lyricsPlainScroll != (ScrollViewer)null)
			{
				_lyricsPlainScroll.ChangeView(null, 0.0, null, true);
				((UIElement)_lyricsPlainScroll).Visibility = Visibility.Visible;
			}
			if (_lyricsSyncedPanel != (StackPanel)null)
			{
				((UIElement)_lyricsSyncedPanel).Visibility = Visibility.Collapsed;
			}
			if (_lyricsGoogleBtn != (HyperlinkButton)null)
			{
				((UIElement)_lyricsGoogleBtn).Visibility = (Visibility)((!text.StartsWith("Aucune parole") && !text.StartsWith("No lyrics")) ? 1 : 0);
			}
		}

		private void UpdateLyricsOverlayTrackInfo(Track track)
		{
			EnsureLyricsOverlayCreated();
			if (_lyricsTrackTitle != (TextBlock)null)
			{
				_lyricsTrackTitle.Text = track.Title;
			}
			if (_lyricsTrackArtist != (TextBlock)null)
			{
				_lyricsTrackArtist.Text = track.Artist;
			}
			UpdateLyricsOffsetUI();
			_displayedLyricsRaw = null;
				ShowPlainLyrics(Strings.Current.IsFr ? "Recherche des paroles..." : "Searching for lyrics...");
		}

		private void UpdateSyncedLyricsDisplay(int newIndex)
		{
			if (_lyricsLineCurrent == (TextBlock)null)
			{
				return;
			}
			string prev = ((newIndex > 0) ? _lrcLines[newIndex - 1].Text : "");
			string curr = ((newIndex >= 0 && newIndex < _lrcLines.Count) ? _lrcLines[newIndex].Text : "");
			string next = ((newIndex + 1 < _lrcLines.Count) ? _lrcLines[newIndex + 1].Text : "");
			if (_lyricsLineCurrent.Text == curr)
			{
				_lyricsLinePrev.Text = prev;
				_lyricsLineNext.Text = next;
				return;
			}
			Storyboard val = new Storyboard();
			DoubleAnimation val2 = new DoubleAnimation
			{
				To = 0.0,
				Duration = TimeSpan.FromMilliseconds(120.0),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)_lyricsLineCurrent);
			Storyboard.SetTargetProperty((Timeline)(object)val2, "Opacity");
			val.Children.Add((Timeline)(object)val2);
			((Timeline)val).Completed += delegate
			{
				_lyricsLinePrev.Text = prev;
				_lyricsLineCurrent.Text = curr;
				_lyricsLineNext.Text = next;
				if (!(((UIElement)_lyricsSyncedPanel).RenderTransform is TranslateTransform))
				{
					((UIElement)_lyricsSyncedPanel).RenderTransform = (Transform)new TranslateTransform();
				}
				Storyboard val3 = new Storyboard();
				DoubleAnimation val4 = new DoubleAnimation
				{
					To = 1.0,
					Duration = TimeSpan.FromMilliseconds(300.0),
					EasingFunction = (EasingFunctionBase)new CubicEase
					{
						EasingMode = EasingMode.EaseOut
					}
				};
				Storyboard.SetTarget((Timeline)(object)val4, (DependencyObject)_lyricsLineCurrent);
				Storyboard.SetTargetProperty((Timeline)(object)val4, "Opacity");
				val3.Children.Add((Timeline)(object)val4);
				DoubleAnimation val5 = new DoubleAnimation
				{
					To = 0.22,
					Duration = TimeSpan.FromMilliseconds(300.0)
				};
				Storyboard.SetTarget((Timeline)(object)val5, (DependencyObject)_lyricsLinePrev);
				Storyboard.SetTargetProperty((Timeline)(object)val5, "Opacity");
				val3.Children.Add((Timeline)(object)val5);
				DoubleAnimation val6 = new DoubleAnimation
				{
					To = 0.22,
					Duration = TimeSpan.FromMilliseconds(300.0)
				};
				Storyboard.SetTarget((Timeline)(object)val6, (DependencyObject)_lyricsLineNext);
				Storyboard.SetTargetProperty((Timeline)(object)val6, "Opacity");
				val3.Children.Add((Timeline)(object)val6);
				DoubleAnimation val7 = new DoubleAnimation
				{
					From = 20.0,
					To = 0.0,
					Duration = TimeSpan.FromMilliseconds(300.0),
					EasingFunction = (EasingFunctionBase)new CubicEase
					{
						EasingMode = EasingMode.EaseOut
					}
				};
				Storyboard.SetTarget((Timeline)(object)val7, (DependencyObject)_lyricsSyncedPanel);
				Storyboard.SetTargetProperty((Timeline)(object)val7, "(UIElement.RenderTransform).(TranslateTransform.Y)");
				val3.Children.Add((Timeline)(object)val7);
				val3.Begin();
			};
			val.Begin();
		}

		public void TickSyncedLyrics(TimeSpan position)
		{
			if (_lrcLines.Count != 0 && _lyricsOverlayOpen)
			{
				Track? currentTrack = (_currentIndex >= 0 && _currentIndex < _library.Count) ? _library[_currentIndex] : _nowPlayingTrack;
				double trackManualOffset = GetTrackLyricsOffset(currentTrack);
				TimeSpan effectivePosition = position + _lrcHeaderOffset + TimeSpan.FromSeconds(trackManualOffset);
				if (effectivePosition < TimeSpan.Zero) effectivePosition = TimeSpan.Zero;

				int num = -1;
				for (int i = 0; i < _lrcLines.Count && _lrcLines[i].Time <= effectivePosition; i++)
				{
					num = i;
				}
				if (num != _lrcCurrentIndex)
				{
					_lrcCurrentIndex = num;
					UpdateSyncedLyricsDisplay(num);
				}
			}
		}

		private static string GetTrackLyricsKey(Track track)
		{
			if (!string.IsNullOrWhiteSpace(track.FilePath))
			{
				return track.FilePath.Trim().ToLowerInvariant();
			}
			if (!string.IsNullOrWhiteSpace(track.Id))
			{
				return track.Id.Trim();
			}
			return ((track.Artist ?? "") + " - " + (track.Title ?? "")).Trim().ToLowerInvariant();
		}

		private double GetTrackLyricsOffset(Track? track)
		{
			if (track == null) return 0.0;
			string key = GetTrackLyricsKey(track);
			lock (_lyricsTrackOffsets)
			{
				if (_lyricsTrackOffsets.TryGetValue(key, out double val))
				{
					return val;
				}
			}
			return 0.0;
		}

		private void AdjustLyricsOffset(double delta)
		{
			Track? track = (_currentIndex >= 0 && _currentIndex < _library.Count) ? _library[_currentIndex] : _nowPlayingTrack;
			if (track == null) return;

			string trackKey = GetTrackLyricsKey(track);
			double current = 0.0;
			lock (_lyricsTrackOffsets)
			{
				_lyricsTrackOffsets.TryGetValue(trackKey, out current);
				current = Math.Round(current + delta, 1);
				if (Math.Abs(current) < 0.01)
				{
					_lyricsTrackOffsets.Remove(trackKey);
					current = 0.0;
				}
				else
				{
					_lyricsTrackOffsets[trackKey] = current;
				}
			}

			SaveLyricsOffsetsAsync();
			UpdateLyricsOffsetUI();

			try
			{
				TickSyncedLyrics(App.AudioEngine.CurrentPosition);
			}
			catch { }
		}

		private void ResetLyricsOffset()
		{
			Track? track = (_currentIndex >= 0 && _currentIndex < _library.Count) ? _library[_currentIndex] : _nowPlayingTrack;
			if (track == null) return;

			string trackKey = GetTrackLyricsKey(track);
			lock (_lyricsTrackOffsets)
			{
				_lyricsTrackOffsets.Remove(trackKey);
			}

			SaveLyricsOffsetsAsync();
			UpdateLyricsOffsetUI();

			try
			{
				TickSyncedLyrics(App.AudioEngine.CurrentPosition);
			}
			catch { }
		}

		private void UpdateLyricsOffsetUI()
		{
			if (_lyricsOffsetText == null) return;
			Track? track = (_currentIndex >= 0 && _currentIndex < _library.Count) ? _library[_currentIndex] : _nowPlayingTrack;
			// Affichage : negatif = paroles plus tot, positif = paroles plus tard (la valeur stockee est l'inverse : position + decalage).
			double offset = -GetTrackLyricsOffset(track);

			if (Math.Abs(offset) < 0.01)
			{
				_lyricsOffsetText.Text = "0.0s";
				_lyricsOffsetText.Opacity = 0.55;
				_lyricsOffsetText.Foreground = (Brush)new SolidColorBrush(Microsoft.UI.Colors.White);
				if (_lyricsOffsetResetBtn != null)
				{
					_lyricsOffsetResetBtn.Visibility = Visibility.Collapsed;
				}
			}
			else
			{
				string sign = offset > 0 ? "+" : "";
				_lyricsOffsetText.Text = $"{sign}{offset:0.0}s";
				_lyricsOffsetText.Opacity = 1.0;
				if (Application.Current.Resources.TryGetValue("AppAccentBrush", out object brushObj) && brushObj is Brush accentBrush)
				{
					_lyricsOffsetText.Foreground = accentBrush;
				}
				if (_lyricsOffsetResetBtn != null)
				{
					_lyricsOffsetResetBtn.Visibility = Visibility.Visible;
				}
			}
		}

		private void LoadLyricsOffsets()
		{
			try
			{
				if (File.Exists(LyricsOffsetsFilePath))
				{
					string json = File.ReadAllText(LyricsOffsetsFilePath);
					var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, double>>(json);
					if (dict != null)
					{
						lock (_lyricsTrackOffsets)
						{
							_lyricsTrackOffsets = new Dictionary<string, double>(dict, StringComparer.OrdinalIgnoreCase);
						}
					}
				}
			}
			catch (Exception ex)
			{
				LogService.Write("LyricsOffsets", ex);
			}
		}

		private void SaveLyricsOffsetsAsync()
		{
			Task.Run(() =>
			{
				try
				{
					string dir = Path.GetDirectoryName(LyricsOffsetsFilePath)!;
					if (!Directory.Exists(dir))
					{
						Directory.CreateDirectory(dir);
					}
					Dictionary<string, double> copy;
					lock (_lyricsTrackOffsets)
					{
						copy = new Dictionary<string, double>(_lyricsTrackOffsets, StringComparer.OrdinalIgnoreCase);
					}
					string json = System.Text.Json.JsonSerializer.Serialize(copy, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
					File.WriteAllText(LyricsOffsetsFilePath, json);
				}
				catch (Exception ex)
				{
					LogService.Write("LyricsOffsets", ex);
				}
			});
		}

		private void OpenLyricsOverlay()
		{
			EnsureLyricsOverlayCreated();
			_lyricsOverlayOpen = true;
			((UIElement)_lyricsOverlay).Visibility = Visibility.Visible;
			Storyboard val = new Storyboard();
			DoubleAnimation val2 = new DoubleAnimation
			{
				To = 1.0,
				Duration = TimeSpan.FromMilliseconds(200.0),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseOut
				}
			};
			Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)_lyricsOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val2, "Opacity");
			val.Children.Add((Timeline)(object)val2);
			if (!(((UIElement)_lyricsOverlay).RenderTransform is CompositeTransform))
			{
				((UIElement)_lyricsOverlay).RenderTransform = (Transform)new CompositeTransform();
			}
			((UIElement)_lyricsOverlay).RenderTransformOrigin = new Point(0.5, 0.5);
			CompositeTransform val3 = (CompositeTransform)((UIElement)_lyricsOverlay).RenderTransform;
			val3.ScaleX = 0.95;
			val3.ScaleY = 0.95;
			val3.TranslateY = 20.0;
			DoubleAnimation val4 = new DoubleAnimation
			{
				To = 1.0,
				Duration = TimeSpan.FromMilliseconds(400.0),
				EasingFunction = (EasingFunctionBase)new ExponentialEase
				{
					EasingMode = EasingMode.EaseOut,
					Exponent = 4.0
				}
			};
			DoubleAnimation val5 = new DoubleAnimation
			{
				To = 1.0,
				Duration = TimeSpan.FromMilliseconds(400.0),
				EasingFunction = (EasingFunctionBase)new ExponentialEase
				{
					EasingMode = EasingMode.EaseOut,
					Exponent = 4.0
				}
			};
			DoubleAnimation val6 = new DoubleAnimation
			{
				To = 0.0,
				Duration = TimeSpan.FromMilliseconds(400.0),
				EasingFunction = (EasingFunctionBase)new ExponentialEase
				{
					EasingMode = EasingMode.EaseOut,
					Exponent = 4.0
				}
			};
			Storyboard.SetTarget((Timeline)(object)val4, (DependencyObject)_lyricsOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val4, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)");
			Storyboard.SetTarget((Timeline)(object)val5, (DependencyObject)_lyricsOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val5, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)");
			Storyboard.SetTarget((Timeline)(object)val6, (DependencyObject)_lyricsOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val6, "(UIElement.RenderTransform).(CompositeTransform.TranslateY)");
			val.Children.Add((Timeline)(object)val4);
			val.Children.Add((Timeline)(object)val5);
			val.Children.Add((Timeline)(object)val6);
			val.Begin();
		}

		private void CloseLyricsOverlay()
		{
			if (_lyricsOverlay == (Grid)null)
			{
				return;
			}
			if (!(((UIElement)_lyricsOverlay).RenderTransform is CompositeTransform))
			{
				((UIElement)_lyricsOverlay).RenderTransform = (Transform)new CompositeTransform();
			}
			_lyricsOverlayOpen = false;
			Storyboard val = new Storyboard();
			DoubleAnimation val2 = new DoubleAnimation
			{
				To = 0.0,
				Duration = TimeSpan.FromMilliseconds(150.0),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			DoubleAnimation val3 = new DoubleAnimation
			{
				To = 10.0,
				Duration = TimeSpan.FromMilliseconds(150.0),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			DoubleAnimation val4 = new DoubleAnimation
			{
				To = 0.98,
				Duration = TimeSpan.FromMilliseconds(150.0),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			DoubleAnimation val5 = new DoubleAnimation
			{
				To = 0.98,
				Duration = TimeSpan.FromMilliseconds(150.0),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)_lyricsOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val2, "Opacity");
			Storyboard.SetTarget((Timeline)(object)val3, (DependencyObject)_lyricsOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val3, "(UIElement.RenderTransform).(CompositeTransform.TranslateY)");
			Storyboard.SetTarget((Timeline)(object)val4, (DependencyObject)_lyricsOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val4, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)");
			Storyboard.SetTarget((Timeline)(object)val5, (DependencyObject)_lyricsOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val5, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)");
			val.Children.Add((Timeline)(object)val2);
			val.Children.Add((Timeline)(object)val3);
			val.Children.Add((Timeline)(object)val4);
			val.Children.Add((Timeline)(object)val5);
			((Timeline)val).Completed += delegate
			{
				if (!_lyricsOverlayOpen)
				{
					((UIElement)_lyricsOverlay).Visibility = Visibility.Collapsed;
				}
			};
			val.Begin();
		}

				private void MiniLyricsButton_Click(object sender, RoutedEventArgs e)
		{
			MiniLyricsButton.IsEnabled = false;
			MiniLyricsButton.IsEnabled = true;
			VisualStateManager.GoToState(MiniLyricsButton, "Normal", true);
			HideInfoOverlay();
			if (_lyricsOverlayOpen)
			{
				CloseLyricsOverlay();
			}
			else
			{
				OpenLyricsOverlay();
			}
		}

		private void LyricsButton_Click(object sender, RoutedEventArgs e)
		{
			LyricsButton.IsEnabled = false;
			LyricsButton.IsEnabled = true;
			VisualStateManager.GoToState(LyricsButton, "Normal", true);
			HideInfoOverlay();
			if (_lyricsOverlayOpen)
			{
				CloseLyricsOverlay();
			}
			else
			{
				OpenLyricsOverlay();
			}
			
		}

		private void LyricsButton_PointerExited(object sender, PointerRoutedEventArgs e)
		{
			AnimationHelper.ApplyBouncyScale((UIElement)LyricsButton, 1f);
		}

		private void LyricsButton_PointerEntered(object sender, PointerRoutedEventArgs e)
		{
			AnimationHelper.ApplyBouncyScale((UIElement)LyricsButton, 1.05f);
		}
	}
