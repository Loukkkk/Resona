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

	// Informations d'un son : panneau de details et recherche automatique des tags.
	public sealed partial class MainWindow
	{
		public async Task<bool> ShowAutoTagDialogAsync(Track track)
		{
			string coverPath = track.CoverArtPath;
			string originalCoverArtPath = track.CoverArtPath;
			ImageSource? initialCover = (!string.IsNullOrEmpty(coverPath) && File.Exists(coverPath)) ? (ImageSource?)CoverCacheService.GetBitmap(coverPath, 140) : null;
			Border coverPlaceholder = new Border
			{
				Width = 140.0,
				Height = 140.0,
				CornerRadius = new CornerRadius(8.0),
				Background = (Brush)Application.Current.Resources["AppSurfaceBrush"],
				Child = (UIElement)new FontIcon
				{
					Glyph = "\ue93c",
					FontSize = 40.0,
					Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
					HorizontalAlignment = HorizontalAlignment.Center,
					VerticalAlignment = VerticalAlignment.Center
				}
			};
			UIElement coverEmptyIcon = coverPlaceholder.Child;
			// La cover est affichee en fond (ImageBrush) et non via un controle Image : le recadrage UniformToFill d'un Image part du bord gauche/haut,
			// alors que le pinceau recadre au centre (cover large, type miniature YouTube).
			void SetCover(ImageSource? source)
			{
				if (source == null)
				{
					coverPlaceholder.Background = (Brush)Application.Current.Resources["AppSurfaceBrush"];
					coverPlaceholder.Child = coverEmptyIcon;
					return;
				}
				coverPlaceholder.Background = new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
				coverPlaceholder.Child = null;
			}
			if (initialCover != null) SetCover(initialCover);
			Button changeCoverBtn = new Button
			{
				Content = (Strings.Current.IsFr ? "Changer la pochette" : "Change cover"),
				HorizontalAlignment = HorizontalAlignment.Center,
				Margin = new Thickness(0.0, 6.0, 0.0, 0.0),
				UseLayoutRounding = true,
				Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
				Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
				BorderThickness = new Thickness(1.0),
				BorderBrush = (Brush)Application.Current.Resources["ControlStrongStrokeColorDefaultBrush"],
				CornerRadius = new CornerRadius(6.0),
				Padding = new Thickness(10.0, 4.0, 10.0, 4.0)
			};
			((ButtonBase)changeCoverBtn).Click += (RoutedEventHandler)async delegate
			{
				FileOpenPicker picker = new FileOpenPicker
				{
					ViewMode = PickerViewMode.Thumbnail,
					FileTypeFilter = { ".jpg", ".jpeg", ".png", ".bmp", ".webp" }
				};
				InitializeWithWindow.Initialize((object)picker, WindowNative.GetWindowHandle((object)this));
				StorageFile file = await picker.PickSingleFileAsync();
				if (file != (StorageFile)null)
				{
					// Image non carree : fenetre de recadrage pour choisir la zone gardee (une image carree est utilisee telle quelle).
					string? chosenCover = await Resona.Helpers.CoverCropper.PickAreaAsync(file.Path, ((UIElement)ContentFrame).XamlRoot, changeCoverBtn);
					if (chosenCover == null) return;
					coverPath = chosenCover;
					BitmapImage bmp2 = CoverCacheService.GetBitmap(coverPath, 140);
					if (bmp2 != (BitmapImage)null)
					{
						SetCover(bmp2);
					}
				}
			};
			TextBox titleBox = new TextBox
			{
				Text = track.Title,
				PlaceholderText = (Strings.Current.IsFr ? "Titre" : "Title")
			};
			TextBox artistBox = new TextBox
			{
				Text = track.Artist,
				PlaceholderText = (Strings.Current.IsFr ? "Artiste" : "Artist")
			};
			TextBox albumBox = new TextBox
			{
				Text = track.Album,
				PlaceholderText = "Album"
			};
			TextBox genreBox = new TextBox
			{
				Text = (track.Genre ?? ""),
				PlaceholderText = "Genre"
			};
			TextBox yearBox = new TextBox
			{
				Text = ((track.Year > 0) ? track.Year.ToString() : ""),
				PlaceholderText = (Strings.Current.IsFr ? "Année" : "Year")
			};
			TextBox trackNumBox = new TextBox
			{
				Text = ((track.TrackNumber > 0) ? track.TrackNumber.ToString() : ""),
				PlaceholderText = (Strings.Current.IsFr ? "Piste" : "Track")
			};
			Button searchCoverBtn = new Button
			{
				Content = (Strings.Current.IsFr ? "Chercher en ligne" : "Search online"),
				HorizontalAlignment = HorizontalAlignment.Center,
				Margin = new Thickness(0.0, 6.0, 0.0, 0.0),
				UseLayoutRounding = true,
				Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
				Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
				BorderThickness = new Thickness(1.0),
				BorderBrush = (Brush)Application.Current.Resources["ControlStrongStrokeColorDefaultBrush"],
				CornerRadius = new CornerRadius(6.0),
				Padding = new Thickness(10.0, 4.0, 10.0, 4.0)
			};
			((ButtonBase)searchCoverBtn).Click += (RoutedEventHandler)async delegate
			{
				string term = App.CoverArt.BuildCoverSearchQuery(titleBox.Text, artistBox.Text, albumBox.Text);
				object originalContent = ((ContentControl)searchCoverBtn).Content;
				((ContentControl)searchCoverBtn).Content = (Strings.Current.IsFr ? "Recherche..." : "Searching...");
				((Control)searchCoverBtn).IsEnabled = false;
				// Pochettes officielles (Apple) d'abord, puis le web : les vraies pochettes carrees sont en tete au lieu de resultats web aleatoires.
				string appleTerm = term.EndsWith(" music", StringComparison.OrdinalIgnoreCase) ? term.Substring(0, term.Length - 6) : term;
				Task<List<string>> officialCoversTask = App.CoverArt.SearchAppleMusicImagesAsync(appleTerm, 4);
				Task<List<string>> webCoversTask = App.CoverArt.SearchGoogleImagesAsync(term, 12);
				await Task.WhenAll(officialCoversTask, webCoversTask);
				List<string> results = officialCoversTask.Result.Concat(webCoversTask.Result).Distinct().Take(12).ToList();
				((ContentControl)searchCoverBtn).Content = originalContent;
				((Control)searchCoverBtn).IsEnabled = true;
				if (results.Count == 0)
				{
					HyperlinkButton googleBtn = new HyperlinkButton
					{
						Content = "Chercher sur Google Images",
						NavigateUri = new Uri("https://www.google.com/search?tbm=isch&q=" + Uri.EscapeDataString(term))
					};
					Flyout val = new Flyout();
					StackPanel val2 = new StackPanel();
					((Panel)val2).Children.Add((UIElement)new TextBlock
					{
						Text = "Aucune pochette trouvée pour '" + term + "'."
					});
					((Panel)val2).Children.Add((UIElement)googleBtn);
					val.Content = (UIElement)val2;
					Flyout errorFlyout = val;
					((FlyoutBase)errorFlyout).ShowAt((FrameworkElement)searchCoverBtn);
				}
				else
				{
					GridView gridView = new GridView
					{
						SelectionMode = ListViewSelectionMode.None,
						MaxHeight = 400.0
					};
					Grid containerGrid = new Grid
					{
						Width = 520.0
					};
					((Panel)containerGrid).Children.Add((UIElement)gridView);
					Flyout flyout = new Flyout();
					Style style = new Style(typeof(FlyoutPresenter));
					style.Setters.Add((SetterBase)new Setter(FrameworkElement.MaxWidthProperty, (object)600.0));
					style.Setters.Add((SetterBase)new Setter(Control.PaddingProperty, (object)new Thickness(8.0)));
					flyout.FlyoutPresenterStyle = style;
					foreach (string url in results)
					{
						BitmapImage thumbSource;
						try
						{
							thumbSource = new BitmapImage(new Uri(url));
						}
						catch
						{
							continue;
						}
						Border img = new Border
						{
							Width = 150.0,
							Height = 150.0,
							Margin = new Thickness(4.0),
							Background = new ImageBrush { ImageSource = thumbSource, Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center }
						};
						((UIElement)img).Tapped += (TappedEventHandler)delegate
						{
							coverPath = url;
							SetCover(thumbSource);
							((FlyoutBase)flyout).Hide();
						};
						((ItemsControl)gridView).Items.Add((object)img);
					}
					flyout.Content = (UIElement)containerGrid;
					((FlyoutBase)flyout).ShowAt((FrameworkElement)searchCoverBtn);
				}
			};
			StackPanel coverPanel = new StackPanel
			{
				VerticalAlignment = VerticalAlignment.Top,
				Margin = new Thickness(0.0, 0.0, 16.0, 0.0)
			};
			((Panel)coverPanel).Children.Add((UIElement)coverPlaceholder);
			((Panel)coverPanel).Children.Add((UIElement)changeCoverBtn);
			((Panel)coverPanel).Children.Add((UIElement)searchCoverBtn);
			Button searchTagsBtn = new Button
			{
				Content = (object)new TextBlock
				{
					Text = (Strings.Current.IsFr ? "Rechercher métadonnées" : "Search metadata"),
					TextWrapping = TextWrapping.Wrap,
					TextAlignment = TextAlignment.Center
				},
				HorizontalAlignment = HorizontalAlignment.Stretch,
				Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
			};
			Button resetTagsBtn = new Button
			{
				Content = (Strings.Current.IsFr ? "Réinitialiser" : "Reset"),
				HorizontalAlignment = HorizontalAlignment.Stretch,
				Margin = new Thickness(0.0, 8.0, 0.0, 0.0)
			};
			TextBlock statusTextBlock = new TextBlock
			{
				FontSize = 11.0,
				Opacity = 0.6,
				Margin = new Thickness(0.0, 6.0, 0.0, 0.0),
				Foreground = (Brush)Application.Current.Resources["AppControlForegroundBrush"],
				TextWrapping = TextWrapping.Wrap,
				Visibility = Visibility.Collapsed
			};
			// Etat de la recherche de metadonnees : les resultats sont proposes a l'utilisateur, qui choisit le bon (voir le clic sur "Rechercher metadonnees" plus bas).
			Flyout? candidatesFlyout = null;
			List<AutoTagCandidate>? lastCandidates = null;
			string lastCandidatesKey = "";
			void ApplyResultToFields(AutoTagResult? result2)
			{
				if (result2 != null)
				{
					if (!string.IsNullOrWhiteSpace(result2.Title))
					{
						titleBox.Text = result2.Title;
					}
					if (!string.IsNullOrWhiteSpace(result2.Artist))
					{
						artistBox.Text = result2.Artist;
					}
					if (!string.IsNullOrWhiteSpace(result2.Album))
					{
						albumBox.Text = result2.Album;
					}
					if (!string.IsNullOrWhiteSpace(result2.Genre))
					{
						genreBox.Text = result2.Genre;
					}
					if (result2.Year.HasValue)
					{
						yearBox.Text = result2.Year.Value.ToString();
					}
					if (result2.TrackNumber.HasValue)
					{
						trackNumBox.Text = result2.TrackNumber.Value.ToString();
					}
					if (!string.IsNullOrWhiteSpace(result2.CoverPath))
					{
						coverPath = result2.CoverPath;
						try
						{
							SetCover(new BitmapImage(new Uri(result2.CoverPath)));
						}
						catch
						{
						}
					}
					statusTextBlock.Text = (Strings.Current.IsFr ? "\u2705 M\u00e9tadonn\u00e9es trouv\u00e9es et pr\u00e9-remplies." : "\u2705 Metadata found and pre-filled.");
					((UIElement)statusTextBlock).Visibility = Visibility.Visible;
				}
				else
				{
					statusTextBlock.Text = (Strings.Current.IsFr ? "\u26a0\ufe0f Aucune donn\u00e9e trouv\u00e9e \u2014 remplis manuellement." : "\u26a0\ufe0f No data found \u2014 fill manually.");
					((UIElement)statusTextBlock).Visibility = Visibility.Visible;
				}
			}

			// Bouton "Rechercher metadonnees" : propose plusieurs resultats de differentes sources, c'est l'utilisateur qui choisit le bon.
			((ButtonBase)searchTagsBtn).Click += (RoutedEventHandler)async delegate
			{
				((Control)searchTagsBtn).IsEnabled = false;
				object originalContent = ((ContentControl)searchTagsBtn).Content;
				((ContentControl)searchTagsBtn).Content = (object)new TextBlock
				{
					Text = (Strings.Current.IsFr ? "Recherche en cours..." : "Searching..."),
					TextWrapping = TextWrapping.Wrap,
					TextAlignment = TextAlignment.Center
				};
				try
				{
					// Memes champs que la derniere recherche : on rouvre la liste sans relancer les requetes.
					string searchKey = artistBox.Text + "\u0001" + titleBox.Text;
					if (lastCandidates == null || lastCandidatesKey != searchKey)
					{
						bool fieldsEdited = artistBox.Text != track.Artist || titleBox.Text != track.Title;
						lastCandidates = await AutoTagService.SearchCandidatesAsync(artistBox.Text, titleBox.Text, track.Duration, track.FilePath, fieldsEdited);
						lastCandidatesKey = searchKey;
					}
				}
				catch
				{
					lastCandidates = null;
				}
				((ContentControl)searchTagsBtn).Content = originalContent;
				((Control)searchTagsBtn).IsEnabled = true;
				if (lastCandidates == null || lastCandidates.Count == 0)
				{
					ApplyResultToFields(null);
					return;
				}
				ShowCandidatesFlyout(lastCandidates);
			};

			void ShowCandidatesFlyout(List<AutoTagCandidate> candidates)
			{
				StackPanel rows = new StackPanel { Spacing = 4.0 };
				foreach (AutoTagCandidate candidate in candidates)
				{
					rows.Children.Add(BuildCandidateRow(candidate));
				}
				TextBlock header = new TextBlock
				{
					Text = (Strings.Current.IsFr ? "Choisis le bon résultat :" : "Pick the right result:"),
					FontSize = 12.0,
					Opacity = 0.7,
					Margin = new Thickness(2.0, 0.0, 0.0, 6.0)
				};
				ScrollViewer scroll = new ScrollViewer { MaxHeight = 380.0, Width = 440.0, Content = rows };
				StackPanel panel = new StackPanel();
				panel.Children.Add(header);
				panel.Children.Add(scroll);
				candidatesFlyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Bottom };
				candidatesFlyout.ShowAt((FrameworkElement)searchTagsBtn);
			}

			Button BuildCandidateRow(AutoTagCandidate candidate)
			{
				AutoTagResult r = candidate.Result;
				Border thumb = new Border
				{
					Width = 48.0,
					Height = 48.0,
					CornerRadius = new CornerRadius(6.0),
					Background = (Brush)Application.Current.Resources["AppSurfaceBrush"],
					VerticalAlignment = VerticalAlignment.Center
				};
				if (!string.IsNullOrWhiteSpace(r.CoverPath) && Uri.TryCreate(r.CoverPath, UriKind.Absolute, out Uri? coverUri))
				{
					try
					{
						thumb.Background = new ImageBrush { ImageSource = new BitmapImage { UriSource = coverUri, DecodePixelWidth = 96 }, Stretch = Stretch.UniformToFill };
					}
					catch
					{
					}
				}
				else
				{
					thumb.Child = new FontIcon
					{
						Glyph = "\ue93c",
						FontSize = 20.0,
						Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
						HorizontalAlignment = HorizontalAlignment.Center,
						VerticalAlignment = VerticalAlignment.Center
					};
				}
				string details = string.Join(" \u00b7 ", new[] { r.Artist, r.Album, r.Year?.ToString() }.Where(s => !string.IsNullOrWhiteSpace(s)));
				StackPanel texts = new StackPanel { Spacing = 1.0, VerticalAlignment = VerticalAlignment.Center };
				texts.Children.Add(new TextBlock { Text = r.Title ?? "", FontWeight = FontWeights.SemiBold, FontSize = 13.0, TextTrimming = TextTrimming.CharacterEllipsis });
				texts.Children.Add(new TextBlock { Text = details, FontSize = 11.0, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis });
				texts.Children.Add(new TextBlock { Text = candidate.Source, FontSize = 10.0, Opacity = 0.5, TextTrimming = TextTrimming.CharacterEllipsis });
				Grid rowGrid = new Grid { ColumnSpacing = 10.0 };
				rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
				rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
				Grid.SetColumn(texts, 1);
				rowGrid.Children.Add(thumb);
				rowGrid.Children.Add(texts);
				Button rowButton = new Button
				{
					Content = rowGrid,
					HorizontalAlignment = HorizontalAlignment.Stretch,
					HorizontalContentAlignment = HorizontalAlignment.Stretch,
					Padding = new Thickness(8.0, 6.0, 8.0, 6.0)
				};
				rowButton.Click += async delegate
				{
					await ApplyCandidateAsync(candidate);
				};
				return rowButton;
			}

			async Task ApplyCandidateAsync(AutoTagCandidate candidate)
			{
				candidatesFlyout?.Hide();
				try
				{
					if (!string.IsNullOrEmpty(candidate.Mbid))
					{
						statusTextBlock.Text = (Strings.Current.IsFr ? "Chargement des détails..." : "Loading details...");
						((UIElement)statusTextBlock).Visibility = Visibility.Visible;
					}
					AutoTagResult chosen = await AutoTagService.ResolveCandidateAsync(candidate);
					ApplyResultToFields(chosen);
					statusTextBlock.Text = (Strings.Current.IsFr ? "\u2705 Résultat appliqué : " : "\u2705 Result applied: ") + candidate.Source;
				}
				catch
				{
					statusTextBlock.Text = (Strings.Current.IsFr ? "\u26a0\ufe0f Impossible d'appliquer ce résultat." : "\u26a0\ufe0f Could not apply this result.");
				}
				((UIElement)statusTextBlock).Visibility = Visibility.Visible;
			}
			((ButtonBase)resetTagsBtn).Click += (RoutedEventHandler)delegate
			{
				titleBox.Text = track.Title;
				artistBox.Text = track.Artist;
				albumBox.Text = track.Album;
				genreBox.Text = track.Genre ?? "";
				yearBox.Text = ((track.Year > 0) ? track.Year.ToString() : "");
				trackNumBox.Text = ((track.TrackNumber > 0) ? track.TrackNumber.ToString() : "");
				((UIElement)statusTextBlock).Visibility = Visibility.Collapsed;
			};
			Grid tagsActionPanel = new Grid
			{
				ColumnSpacing = 8.0
			};
			tagsActionPanel.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			tagsActionPanel.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			Grid.SetColumn((FrameworkElement)searchTagsBtn, 0);
			Grid.SetColumn((FrameworkElement)resetTagsBtn, 1);
			((Panel)tagsActionPanel).Children.Add((UIElement)searchTagsBtn);
			((Panel)tagsActionPanel).Children.Add((UIElement)resetTagsBtn);
			StackPanel form = new StackPanel
			{
				Spacing = 6.0
			};
			((Panel)form).Children.Add((UIElement)MakeField(Strings.Current.IsFr ? "Titre" : "Title", (FrameworkElement)titleBox));
			((Panel)form).Children.Add((UIElement)MakeField(Strings.Current.IsFr ? "Artiste" : "Artist", (FrameworkElement)artistBox));
			((Panel)form).Children.Add((UIElement)MakeField("Album", (FrameworkElement)albumBox));
			((Panel)form).Children.Add((UIElement)MakeField("Genre", (FrameworkElement)genreBox));
			((Panel)form).Children.Add((UIElement)MakeField(Strings.Current.IsFr ? "Année" : "Year", (FrameworkElement)yearBox));
			((Panel)form).Children.Add((UIElement)MakeField(Strings.Current.IsFr ? "Piste" : "Track", (FrameworkElement)trackNumBox));
			((Panel)form).Children.Add((UIElement)tagsActionPanel);
			((Panel)form).Children.Add((UIElement)statusTextBlock);
			Grid bodyGrid = new Grid
			{
				ColumnSpacing = 16.0,
				Width = 480.0,
				HorizontalAlignment = HorizontalAlignment.Center
			};
			bodyGrid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = GridLength.Auto
			});
			bodyGrid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			Grid.SetColumn((FrameworkElement)coverPanel, 0);
			Grid.SetColumn((FrameworkElement)form, 1);
			((Panel)bodyGrid).Children.Add((UIElement)coverPanel);
			((Panel)bodyGrid).Children.Add((UIElement)form);
			CheckBox writeToFileCheckBox = new CheckBox
			{
				Content = (Strings.Current.IsFr ? "Enregistrer les modifications directement dans le fichier (écraser)" : "Save changes directly to file (overwrite)"),
				IsChecked = App.Settings.Current.AutoTagWriteToFile,
				Margin = new Thickness(0.0, 16.0, 0.0, 0.0),
				Foreground = (Brush)Application.Current.Resources["AppControlForegroundBrush"]
			};
			Grid dialogContentPanel = new Grid();
			dialogContentPanel.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			dialogContentPanel.RowDefinitions.Add(new RowDefinition
			{
				Height = GridLength.Auto
			});
			Grid.SetRow((FrameworkElement)bodyGrid, 0);
			Grid.SetRow((FrameworkElement)writeToFileCheckBox, 1);
			((Panel)dialogContentPanel).Children.Add((UIElement)bodyGrid);
			((Panel)dialogContentPanel).Children.Add((UIElement)writeToFileCheckBox);
			ContentDialog editDialog = new ContentDialog
			{
				Title = (Strings.Current.IsFr ? "Autotag - édition" : "Autotag - Edit"),
				Content = dialogContentPanel,
				PrimaryButtonText = (Strings.Current.IsFr ? "Sauvegarder" : "Save"),
				CloseButtonText = Strings.Current.CS_Annuler,
				DefaultButton = ContentDialogButton.Primary,
				XamlRoot = ((UIElement)ContentFrame).XamlRoot
			};
			ContentDialogResult result = await editDialog.ShowAsync();
			if (result == ContentDialogResult.Primary)
			{
				AutoTagResult data = new AutoTagResult
				{
					Title = titleBox.Text,
					Artist = artistBox.Text,
					Album = albumBox.Text,
					Genre = genreBox.Text,
					Year = (int.TryParse(yearBox.Text, out var y) ? new int?(y) : ((int?)null)),
					TrackNumber = (int.TryParse(trackNumBox.Text, out var tn) ? new int?(tn) : ((int?)null)),
					CoverPath = coverPath
				};
				bool saved = false;
				if (titleBox.Text != track.Title || artistBox.Text != track.Artist || albumBox.Text != track.Album || genreBox.Text != (track.Genre ?? "") || yearBox.Text != ((track.Year > 0) ? track.Year.ToString() : "") || trackNumBox.Text != ((track.TrackNumber > 0) ? track.TrackNumber.ToString() : ""))
				{
					saved = true;
					track.Title = data.Title ?? track.Title;
					track.Artist = data.Artist ?? track.Artist;
					track.Album = data.Album ?? track.Album;
					track.Genre = data.Genre ?? track.Genre ?? "";
					if (data.Year.HasValue)
					{
						track.Year = data.Year.Value;
					}
					if (data.TrackNumber.HasValue)
					{
						track.TrackNumber = data.TrackNumber.Value;
					}
				}
				if (coverPath != track.CoverArtPath && !string.IsNullOrWhiteSpace(coverPath))
				{
					string coverDir = AppPaths.CoversDir;
					Directory.CreateDirectory(coverDir);
					string newCoverName = $"{track.Id}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.jpg";
					string coverDest = Path.Combine(coverDir, newCoverName);
					try
					{
						// La nouvelle image est obtenue AVANT de toucher aux anciennes : si elle echoue, le son garde sa pochette.
						byte[]? newBytes = null;
						if (coverPath.StartsWith("http", StringComparison.OrdinalIgnoreCase))
						{
							// Beaucoup de sites refusent un client inconnu : on se presente comme un navigateur.
							using HttpClient hc = new HttpClient { Timeout = TimeSpan.FromSeconds(20.0) };
							hc.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
							hc.DefaultRequestHeaders.Add("Accept", "image/avif,image/webp,image/*,*/*;q=0.8");
							newBytes = await hc.GetByteArrayAsync(coverPath);
						}
						else if (File.Exists(coverPath))
						{
							newBytes = await File.ReadAllBytesAsync(coverPath);
						}
						if (newBytes != null)
						{
							// Certains sites repondent avec une page web a la place de l'image.
							if (newBytes.Length < 12 || newBytes[0] == (byte)'<')
							{
								throw new InvalidDataException(Strings.Current.IsFr ? "Le site n'a pas renvoyé une image." : "The site did not return an image.");
							}
							foreach (string old in Directory.GetFiles(coverDir, track.Id + "*.jpg"))
							{
								try { File.Delete(old); } catch { }
							}
							await File.WriteAllBytesAsync(coverDest, newBytes);
							await CoverCacheService.PreloadAsync(coverDest, 140);
							track.CoverArtPath = coverDest;
							saved = true;
						}
					}
					catch (Exception ex)
					{
						LogService.Write("AutoTag", ex, "recuperation de la pochette " + coverPath);
						try
						{
							await new ContentDialog
							{
								Title = (Strings.Current.IsFr ? "Pochette impossible à récupérer" : "Could not get the cover"),
								CenterCloseButton = true,
								Content = new TextBlock
								{
									Text = (Strings.Current.IsFr ? "Choisis une autre image.\n" : "Pick another image.\n") + FriendlyFileError(ex),
									TextWrapping = TextWrapping.Wrap
								},
								CloseButtonText = "OK",
								XamlRoot = ((UIElement)ContentFrame).XamlRoot
							}.ShowAsync();
						}
						catch
						{
						}
					}
				}
				// Pochette choisie auparavant sans ecrire dans le fichier (nom propre au son : "{Id}_...") : si la case est maintenant cochee,
				// il faut l'ecrire meme si rien d'autre n'a change dans la fenetre.
				bool pendingCover = ((ToggleButton)writeToFileCheckBox).IsChecked == true
					&& !string.IsNullOrEmpty(track.CoverArtPath)
					&& Path.GetFileName(track.CoverArtPath).StartsWith(track.Id + "_", StringComparison.OrdinalIgnoreCase)
					&& File.Exists(track.CoverArtPath);
				if (pendingCover) saved = true;
				if (saved && ((ToggleButton)writeToFileCheckBox).IsChecked == true)
				{
					data.CoverPath = track.CoverArtPath;
					var writeResult = await AutoTagService.WriteMetadataAsync(track.FilePath, data);
					bool written = writeResult.Success;
					if (!written && writeResult.Error != null)
					{
						// Les modifications restent enregistrees dans Resona, mais le fichier n'a pas pu etre modifie : on le dit plutot que d'echouer en silence.
						try
						{
							await new ContentDialog
							{
								Title = (Strings.Current.IsFr ? "Écriture dans le fichier impossible" : "Could not write to the file"),
								CenterCloseButton = true,
								Content = new TextBlock
								{
									Text = (Strings.Current.IsFr
										? "Les modifications sont enregistrées dans Resona, mais pas dans le fichier :\n"
										: "Your changes are saved in Resona, but not in the file:\n") + FriendlyFileError(writeResult.Error),
									TextWrapping = TextWrapping.Wrap
								},
								CloseButtonText = "OK",
								XamlRoot = ((UIElement)ContentFrame).XamlRoot
							}.ShowAsync();
						}
						catch
						{
						}
					}
					if (written && (pendingCover || !string.Equals(track.CoverArtPath, originalCoverArtPath, StringComparison.OrdinalIgnoreCase)))
					{
						// Le FolderWatcher relit le fichier moins d'une seconde apres l'ecriture : il retrouve la pochette integree sous sa cle de cache
						// (album, ou empreinte de l'image) et ne reecrit PAS un fichier de cache qui existe deja. Sans ce qui suit, l'ancienne pochette
						// de l'album revenait apres ~1 s. On pose donc la nouvelle pochette sous cette meme cle (ecrasement), comme le fera le watcher.
						try
						{
							string intermediateCover = track.CoverArtPath;
							byte[] newCoverBytes = await File.ReadAllBytesAsync(intermediateCover);
							string embeddedKey = CoverArtService.GetEmbeddedCoverKey(!string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.AlbumArtist : track.Artist, track.Album, track.Id, newCoverBytes);
							string keyedPath = Path.Combine(AppPaths.CoversDir, embeddedKey + ".jpg");
							if (!string.Equals(keyedPath, intermediateCover, StringComparison.OrdinalIgnoreCase))
							{
								await File.WriteAllBytesAsync(keyedPath, newCoverBytes);
								CoverCacheService.ClearCache(keyedPath);   // l'ancienne image decodee pour ce chemin ne doit plus etre reutilisee
								await CoverCacheService.PreloadAsync(keyedPath, 140);
								track.CoverArtPath = keyedPath;
								try { File.Delete(intermediateCover); } catch { }
							}
						}
						catch
						{
						}
					}
					App.Settings.Current.AutoTagWriteToFile = true;
					App.Settings.SaveSync();
				}
				else if (((ToggleButton)writeToFileCheckBox).IsChecked == false && App.Settings.Current.AutoTagWriteToFile)
				{
					App.Settings.Current.AutoTagWriteToFile = false;
					App.Settings.SaveSync();
				}
				if (saved)
				{
					await App.Cache.UpdateTrackAsync(track);
					if (App.NowPlayingId == track.Id)
					{
						((ContentControl)NowPlayingTitle).Content = track.Title;
						UpdateMiniPlayerUI(track);
						App.DiscordRpc?.UpdatePresence(track, isPlaying: true);
						((ContentControl)NowPlayingArtist).Content = track.Artist;
						((ContentControl)NowPlayingAlbum).Content = track.Album;
						if (!string.IsNullOrEmpty(track.CoverArtPath))
						{
							BitmapImage bmp = CoverCacheService.GetBitmap(track.CoverArtPath, 140);
							if (bmp != (BitmapImage)null)
							{
								NowPlayingCover.Source = (ImageSource)bmp;
								((UIElement)NowPlayingPlaceholderIcon).Visibility = Visibility.Collapsed;
							}
							if (!string.Equals(track.CoverArtPath, originalCoverArtPath, StringComparison.OrdinalIgnoreCase) || ((ToggleButton)writeToFileCheckBox).IsChecked == true)
							{
								// La pochette visible du lecteur ne vient pas de NowPlayingCover.Source seul : on passe par le chemin normal, et on recalcule la couleur.
								// Meme chemin mais nouvelle image (fichier reecrit) : sans cet oubli, le lecteur la croirait deja affichee.
								GetFadeState(NowPlayingCoverBorder).ShownKey = null;
								SetPlayerCover(track.CoverArtPath);
								UpdatePlayerBarColorAsync(track);
							}
						}
					}
					_libraryPageInstance?.SetTracks(_library);
				}
				return true;
			}
			return false;
		}

		/// <summary>Message d'erreur dans la langue de l'app : les messages .NET / Windows suivent la langue du systeme, d'ou des fenetres moitie francais, moitie anglais.</summary>
		private static string FriendlyFileError(Exception ex) => ex is HttpRequestException
			? (Strings.Current.IsFr ? "Le site n'a pas répondu ou a refusé la demande." : "The site did not respond or refused the request.")
			: FriendlyFileError(ex.Message);

		private static string FriendlyFileError(string? raw)
		{
			bool fr = Strings.Current.IsFr;
			string text = raw ?? "";
			string low = text.ToLowerInvariant();
			if (low.Contains("being used by another process") || low.Contains("utilisé par un autre processus") || low.Contains("sharing violation"))
				return fr ? "Le fichier est utilisé par un autre programme (ou en cours de diffusion). Ferme-le puis réessaie." : "The file is being used by another program (or is being streamed). Close it and try again.";
			if (low.Contains("access to the path") || low.Contains("access is denied") || low.Contains("accès refusé") || low.Contains("l'accès au chemin") || low.Contains("read-only") || low.Contains("lecture seule"))
				return fr ? "Accès refusé : le fichier est en lecture seule ou protégé." : "Access denied: the file is read-only or protected.";
			if (low.Contains("could not find") || low.Contains("introuvable") || low.Contains("no such file"))
				return fr ? "Fichier introuvable." : "File not found.";
			return text;
		}

		public async void ShowTrackInfo(Track track)
		{
			if (track == null)
			{
				return;
			}
			EnsureInfoOverlayCreated();
			if (_infoTrackTitle != (TextBlock)null)
			{
				_infoTrackTitle.Text = track.Title;
			}
			if (_infoTrackArtist != (TextBlock)null)
			{
				_infoTrackArtist.Text = track.Artist;
			}
			if (_infoContent != (TextBlock)null)
			{
				_infoContent.Text = Strings.Current.TrackInfo_Loading;
			}
			if (_infoOverlay != (Grid)null)
			{
				((UIElement)_infoOverlay).Visibility = Visibility.Visible;
			}
			_infoOverlayOpen = true;
			Storyboard sb = new Storyboard();
			DoubleAnimation fi = new DoubleAnimation
			{
				To = 1.0,
				Duration = new Duration(TimeSpan.FromMilliseconds(200.0)),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseOut
				}
			};
			Storyboard.SetTarget((Timeline)(object)fi, (DependencyObject)_infoOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)fi, "Opacity");
			sb.Children.Add((Timeline)(object)fi);
			if (!(((UIElement)_infoOverlay).RenderTransform is CompositeTransform))
			{
				((UIElement)_infoOverlay).RenderTransform = (Transform)new CompositeTransform();
			}
			((UIElement)_infoOverlay).RenderTransformOrigin = new Point(0.5, 0.5);
			CompositeTransform transform = (CompositeTransform)((UIElement)_infoOverlay).RenderTransform;
			transform.ScaleX = 0.95;
			transform.ScaleY = 0.95;
			transform.TranslateY = 20.0;
			DoubleAnimation sx = new DoubleAnimation
			{
				To = 1.0,
				Duration = new Duration(TimeSpan.FromMilliseconds(400.0)),
				EasingFunction = (EasingFunctionBase)new ExponentialEase
				{
					EasingMode = EasingMode.EaseOut,
					Exponent = 4.0
				}
			};
			DoubleAnimation sy = new DoubleAnimation
			{
				To = 1.0,
				Duration = new Duration(TimeSpan.FromMilliseconds(400.0)),
				EasingFunction = (EasingFunctionBase)new ExponentialEase
				{
					EasingMode = EasingMode.EaseOut,
					Exponent = 4.0
				}
			};
			DoubleAnimation ty = new DoubleAnimation
			{
				To = 0.0,
				Duration = new Duration(TimeSpan.FromMilliseconds(400.0)),
				EasingFunction = (EasingFunctionBase)new ExponentialEase
				{
					EasingMode = EasingMode.EaseOut,
					Exponent = 4.0
				}
			};
			Storyboard.SetTarget((Timeline)(object)sx, (DependencyObject)_infoOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)sx, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)");
			Storyboard.SetTarget((Timeline)(object)sy, (DependencyObject)_infoOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)sy, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)");
			Storyboard.SetTarget((Timeline)(object)ty, (DependencyObject)_infoOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)ty, "(UIElement.RenderTransform).(CompositeTransform.TranslateY)");
			sb.Children.Add((Timeline)(object)sx);
			sb.Children.Add((Timeline)(object)sy);
			sb.Children.Add((Timeline)(object)ty);
			sb.Begin();
			if (string.IsNullOrWhiteSpace(track.Artist) || track.Artist.Equals("Inconnu", StringComparison.OrdinalIgnoreCase) || track.Artist.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || track.Artist.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase) || track.Artist.Equals("Artiste inconnu", StringComparison.OrdinalIgnoreCase))
			{
				if (_infoContent != (TextBlock)null)
				{
					_infoContent.Text = Strings.Current.TrackInfo_NoBio;
				}
				return;
			}
			try
			{
				using HttpClient http = new HttpClient();
				http.DefaultRequestHeaders.Add("User-Agent", "Resona/1.0");
				string artistEncoded = Uri.EscapeDataString(track.Artist);
				string lang = (Strings.Current.IsFr ? "fr" : "en");
				string url = $"https://{lang}.wikipedia.org/w/api.php?action=query&generator=search&gsrsearch={artistEncoded}&gsrlimit=1&prop=extracts&exintro&explaintext&format=json";
				HttpResponseMessage response = await http.GetAsync(url);
				response.EnsureSuccessStatusCode();
				JsonDocument root = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
				JsonElement pages = root.RootElement.GetProperty("query").GetProperty("pages");
				string infoText = Strings.Current.TrackInfo_NoBio;
				bool isDisambiguation = false;
				foreach (JsonProperty item3 in pages.EnumerateObject())
				{
					if (item3.Value.TryGetProperty("extract", out var extractElement))
					{
						string extract = extractElement.GetString() ?? "";
						if (!string.IsNullOrWhiteSpace(extract))
						{
							infoText = extract;
                        if (extract.Contains("may refer to:", StringComparison.OrdinalIgnoreCase) || extract.Contains("peut faire r", StringComparison.OrdinalIgnoreCase) || extract.Contains("est une page d'homonymie", StringComparison.OrdinalIgnoreCase) || extract.Contains("may also refer to:", StringComparison.OrdinalIgnoreCase))
                        {
								isDisambiguation = true;
							}
							break;
						}
					}
					extractElement = default(JsonElement);
				}
				if (isDisambiguation)
				{
					string artistEncodedWithSuffix = Uri.EscapeDataString(string.Concat(str1: Strings.Current.IsFr ? " musique" : " musician", str0: track.Artist));
					url = $"https://{lang}.wikipedia.org/w/api.php?action=query&generator=search&gsrsearch={artistEncodedWithSuffix}&gsrlimit=1&prop=extracts&exintro&explaintext&format=json";
					response = await http.GetAsync(url);
					response.EnsureSuccessStatusCode();
					root = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
					if (root.RootElement.GetProperty("query").TryGetProperty("pages", out pages))
					{
						foreach (JsonProperty item4 in pages.EnumerateObject())
						{
							if (item4.Value.TryGetProperty("extract", out var extractElement2))
							{
								string extract2 = extractElement2.GetString() ?? "";
								if (!string.IsNullOrWhiteSpace(extract2))
								{
									infoText = extract2;
									break;
								}
							}
							extractElement2 = default(JsonElement);
						}
					}
				}
				if (_infoContent != (TextBlock)null)
				{
					_infoContent.Text = infoText;
				}
			}
			catch (Exception ex)
			{
				if (_infoContent != (TextBlock)null)
				{
					_infoContent.Text = string.Format(Strings.Current.TrackInfo_Error, ex.Message);
				}
			}
		}

		private void EnsureInfoOverlayCreated()
		{
			if (!(_infoOverlay != (Grid)null))
			{
				StackPanel val = new StackPanel
				{
					Spacing = 20.0,
					VerticalAlignment = VerticalAlignment.Center,
					HorizontalAlignment = HorizontalAlignment.Center,
					MaxWidth = 800.0
				};
				_infoTrackTitle = new TextBlock
				{
					FontSize = 32.0,
					FontWeight = FontWeights.Bold,
					TextWrapping = TextWrapping.Wrap,
					TextAlignment = TextAlignment.Center
				};
				_infoTrackArtist = new TextBlock
				{
					FontSize = 20.0,
					Opacity = 0.8,
					Margin = new Thickness(0.0, 0.0, 0.0, 20.0),
					TextWrapping = TextWrapping.Wrap,
					TextAlignment = TextAlignment.Center
				};
				_infoContent = new TextBlock
				{
					FontSize = 16.0,
					Opacity = 0.9,
					TextWrapping = TextWrapping.Wrap,
					IsTextSelectionEnabled = true
				};
				((Panel)val).Children.Add((UIElement)_infoTrackTitle);
				((Panel)val).Children.Add((UIElement)_infoTrackArtist);
				((Panel)val).Children.Add((UIElement)_infoContent);
				((Panel)val).Background = (Brush)new SolidColorBrush(Colors.Transparent);
				((UIElement)val).PointerPressed += (PointerEventHandler)delegate
				{
					((UIElement)_infoOverlay).Visibility = Visibility.Collapsed;
				};
				ScrollViewer val2 = new ScrollViewer
				{
					Content = val,
					Padding = new Thickness(32.0, 24.0, 32.0, 40.0),
					VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
					HorizontalAlignment = HorizontalAlignment.Stretch
				};
				Microsoft.UI.Xaml.Shapes.Rectangle val3 = new Microsoft.UI.Xaml.Shapes.Rectangle
				{
					Fill = (Brush)new SolidColorBrush(ColorHelper.FromArgb((byte)220, (byte)0, (byte)0, (byte)0))
				};
				_infoOverlay = new Grid
				{
					Visibility = Visibility.Collapsed,
					Opacity = 0.0,
					HorizontalAlignment = HorizontalAlignment.Stretch,
					VerticalAlignment = VerticalAlignment.Stretch
				};
				Grid.SetRowSpan((FrameworkElement)_infoOverlay, 2);
				Canvas.SetZIndex((UIElement)_infoOverlay, 100);
				((Panel)_infoOverlay).Children.Add((UIElement)val3);
				((Panel)_infoOverlay).Children.Add((UIElement)val2);
				((UIElement)_infoOverlay).PointerPressed += (PointerEventHandler)delegate(object s, PointerRoutedEventArgs e)
				{
					HideInfoOverlay();
					e.Handled = true;
				};
				((Panel)RootGrid).Children.Add((UIElement)_infoOverlay);
			}
		}

		private void HideInfoOverlay()
		{
			if (!_infoOverlayOpen || _infoOverlay == (Grid)null)
			{
				return;
			}
			_infoOverlayOpen = false;
			Storyboard val = new Storyboard();
			DoubleAnimation val2 = new DoubleAnimation
			{
				To = 0.0,
				Duration = new Duration(TimeSpan.FromMilliseconds(150.0)),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			DoubleAnimation val3 = new DoubleAnimation
			{
				To = 10.0,
				Duration = new Duration(TimeSpan.FromMilliseconds(150.0)),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			DoubleAnimation val4 = new DoubleAnimation
			{
				To = 0.98,
				Duration = new Duration(TimeSpan.FromMilliseconds(150.0)),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			DoubleAnimation val5 = new DoubleAnimation
			{
				To = 0.98,
				Duration = new Duration(TimeSpan.FromMilliseconds(150.0)),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseIn
				}
			};
			Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)_infoOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val2, "Opacity");
			Storyboard.SetTarget((Timeline)(object)val3, (DependencyObject)_infoOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val3, "(UIElement.RenderTransform).(CompositeTransform.TranslateY)");
			Storyboard.SetTarget((Timeline)(object)val4, (DependencyObject)_infoOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val4, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)");
			Storyboard.SetTarget((Timeline)(object)val5, (DependencyObject)_infoOverlay);
			Storyboard.SetTargetProperty((Timeline)(object)val5, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)");
			val.Children.Add((Timeline)(object)val2);
			val.Children.Add((Timeline)(object)val3);
			val.Children.Add((Timeline)(object)val4);
			val.Children.Add((Timeline)(object)val5);
			((Timeline)val).Completed += delegate
			{
				if (!_infoOverlayOpen)
				{
					((UIElement)_infoOverlay).Visibility = Visibility.Collapsed;
				}
			};
			val.Begin();
		}
	}
