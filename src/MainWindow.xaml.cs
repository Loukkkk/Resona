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

	public sealed partial class MainWindow : Window
	{

		private enum PlaybackMode
		{
			Off,
			RepeatAll,
			RepeatOne,
			Shuffle
		}

		private record LrcLine(TimeSpan Time, string Text);

		private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);


		private string? _pendingNavTag;

		private bool _pendingNavIsSettings;

		private object? _pendingNavParameter;

		private bool _isNavigating;

		public static bool LastClickWasXButton;

		private ITaskbarList3 _taskbar;

		private THUMBBUTTON _thumbPlay;

		private THUMBBUTTON _thumbPrev;

		private THUMBBUTTON _thumbNext;

		private nint _hIconPlay;

		private nint _hIconPause;

		private MediaPlayer _smtcPlayer;

		private SystemMediaTransportControls _smtc;

		private object? _lastNavSelectedItem;

		private List<Track> _library;

		private LibraryPage? _libraryPageInstance;

		private AlbumsPage? _albumsPageInstance;

		private PlaylistsPage? _playlistsPageInstance;

		private ArtistsPage? _artistsPageInstance;

		private GenresPage? _genresPageInstance;

		private FoldersPage? _foldersPageInstance;

		private StatisticsPage? _statisticsPageInstance;

		private DownloadPage? _downloadPageInstance;

		private QueuePage? _queuePageInstance;

		private ListenPage? _listenPageInstance;

		private int _currentIndex;

		private string? _nowPlayingId;

		private string? _nowPlayingFilePath;

		private List<Track> _queue;
		// Son actuellement lu (référence directe) : permet à Up Next d'afficher le son en cours même s'il n'est pas dans _library (ex : sons lancés depuis une playlist)
		private Track? _nowPlayingTrack;
		// Anti-rebond des changements de son manuels (suivant / précédent) : en cas de clics rapides,
		// seul le dernier son déclenche le travail lourd (lecture, pochette, couleurs, paroles...).
		private bool _manualSkipPending;
		private int _skipDebounceToken;

		private int _queueIndex;

		private Stack<Track> _playbackHistory;

		private Stack<Track> _playbackFuture;

		private readonly List<Track> _manualQueue;

		private string? _queueSourceName;

		private bool _isCurrentlyPlayingManualQueue;

		private bool _isUpNextPanelOpen;

		private static readonly Dictionary<string, Color?> _coverColorCache = new Dictionary<string, Color?>();

		private PlaybackMode _playbackMode;

		private readonly Random _random;

		private List<Track> _shuffleUpcoming;

		private DispatcherTimer? _positionTimer;

		// Chargement d'un nouveau son en cours (de l'affichage du son dans la barre jusqu'au retour de PlayAsync) : pendant ce temps le moteur joue encore
		// l'ANCIEN son (analyse de normalisation, preparation du mix...), donc le timer ne doit pas recaler la barre / le temps / le maximum sur lui.
		private bool _trackLoading;
		private int _trackLoadSeq;
		private long _trackLoadStartTick;

		private bool _isSliderDragging;

		private bool _crossfadeTriggered;
		private long _lastCrossfadeTriggerTick;
		private long _lastSeekTick;   // dernier deplacement manuel de la tete de lecture : pas d'enchainement automatique dans la foulee

		private List<LrcLine> _lrcLines;

		private int _lrcCurrentIndex;

		private bool _lyricsOverlayOpen;

		private Grid? _lyricsOverlay;

		private TextBlock? _lyricsLinePrev;

		private TextBlock? _lyricsLineCurrent;

		private TextBlock? _lyricsLineNext;

		private TextBlock? _lyricsTrackTitle;

		private TextBlock? _lyricsTrackArtist;

		private ScrollViewer? _lyricsPlainScroll;

		private StackPanel? _lyricsPlainContentPanel;

		private TextBlock? _lyricsPlainText;

		private HyperlinkButton? _lyricsGoogleBtn;

		private StackPanel? _lyricsSyncedPanel;

		private Border? _lyricsOffsetBar;

		private TextBlock? _lyricsOffsetText;

		private Button? _lyricsOffsetResetBtn;

		private TimeSpan _lrcHeaderOffset = TimeSpan.Zero;

		private static readonly string LyricsOffsetsFilePath = System.IO.Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"Resona",
			"lyrics_offsets.json");

		private Dictionary<string, double> _lyricsTrackOffsets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

		private Grid? _navMainContentGrid;

		private UIElement? _navShadowCaster;

		private const int DWMWA_BORDER_COLOR = 34;

		private const int DWMWA_CAPTION_COLOR = 35;

		private WndProcDelegate? _wndProcDelegate;

		private nint _originalWndProc;

		private const int GWLP_WNDPROC = -4;

		private const uint WM_GETMINMAXINFO = 36u;

		private const uint WM_COMMAND = 273u;

		private const uint THBN_CLICKED = 6144u;

		private const int MinWidthPx = 1200;

		private const int MinHeightPx = 600;

		private const double GradientFadeHeight = 600.0;

		private const double ColorLayerExtraPad = 0.0;

		private Color? _gradientStartColor;

		private Color? _gradientEndColor;

		private static readonly Thickness NavContentBorderDefault = new Thickness(0.0, 1.0, 0.0, 0.0);

		private static readonly Thickness NavContentBorderMinimal = new Thickness(0.0, 1.0, 0.0, 0.0);

		private static readonly Thickness NavContentBorderHidden = new Thickness(0.0);

		private bool _isNowPlayingModeActive;

		// Fond flou / pochette centrale du mode "grosse cover" : suivi du chargement pour que les couleurs apparaissent
		// en meme temps que le texte du nouveau son (voir UpdateNowPlayingBackground / AnimateTrackChange).
		private string? _npBgPath;                 // pochette actuellement appliquee (ou en cours de chargement)
		private string? _npBlurAppliedPath;        // pochette dont le fond flou est reellement affiche
		private int _npBgToken;                    // invalide les calculs asynchrones d'un son depasse
		private bool _npBlurFadePending;           // le fondu du fond attend que le nouveau flou soit pret
		private readonly Dictionary<string, byte[]> _npBlurCache = new();
		private readonly Queue<string> _npBlurCacheOrder = new();

		private Color _lastComputedAvgColor;

		private bool _isManuallyClosingPane;

		private static readonly SolidColorBrush transparentBrush = new SolidColorBrush(Colors.Transparent);

		private bool _isFetchingCovers;

		private HashSet<string> _failedCoverSearches;

		private bool _scanInProgress;

		private bool _rescanPending;
		private int _analysisRunning;   // 1 pendant qu'une analyse de normalisation de la bibliotheque est en cours (une seule a la fois)

		private readonly HashSet<string> _dirtyPaths;

		private readonly object _dirtyLock;

		private Storyboard? _scanStoryboard;

		private const double LyricsButtonApproxWidthPx = 92.0;

		private const double UpNextButtonApproxWidthPx = 30.0;

		private const double MiniPlayerButtonApproxWidthPx = 30.0;

		private const double PlaybackControlsWideWidthPx = 1900.0;

		private Grid? _infoOverlay;

		private bool _infoOverlayOpen;

		private TextBlock? _infoTrackTitle;

		private TextBlock? _infoTrackArtist;

		private TextBlock? _infoContent;

		private double _previousVolume;

		private List<Track> _upNextDisplayList;

		private ObservableCollection<Track> _upNextObsList;

		private bool _isMiniPlayerMode;
		// Pochette du mini lecteur : decodee une seule fois (720 px max) et partagee entre le fond et l'image.
		private string? _miniCoverPath;
		private BitmapImage? _miniCoverBitmap;

		private int _savedMainWindowWidth;

		private int _savedMainWindowHeight;

		private int _savedMainWindowX;

		private int _savedMainWindowY;

		public MainWindow()
		{
			_library = new List<Track>();
			_currentIndex = -1;
			_queue = new List<Track>();
			_queueIndex = -1;
			_playbackHistory = new Stack<Track>();
			_playbackFuture = new Stack<Track>();
			_manualQueue = new List<Track>();
			_queueSourceName = null;
			_isCurrentlyPlayingManualQueue = false;
			_isUpNextPanelOpen = false;
			_playbackMode = PlaybackMode.Off;
			_random = new Random();
			_shuffleUpcoming = new List<Track>();
			_lrcLines = new List<LrcLine>();
			_lrcCurrentIndex = -1;
			_lyricsOverlayOpen = false;
			LoadLyricsOffsets();
			_isNowPlayingModeActive = false;
			_lastComputedAvgColor = Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
			_isManuallyClosingPane = false;
			_isFetchingCovers = false;
			_failedCoverSearches = new HashSet<string>();
			_scanInProgress = false;
			_rescanPending = false;
			_dirtyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			_dirtyLock = new object();
			_infoOverlayOpen = false;
			_previousVolume = 50.0;
			_upNextDisplayList = new List<Track>();
			_upNextObsList = new ObservableCollection<Track>();
			_isMiniPlayerMode = false;
			try
			{
				SetCurrentProcessExplicitAppUserModelID("Resona");
				CreateStartMenuShortcut();
			}
			catch (Exception ex)
			{
				LogService.Write("Startup", ex);
			}
			InitSMTC();
			InitializeComponent();
			((Window)this).AppWindow.Closing += AppWindow_Closing;
			int windowWidth = App.Settings.Current.WindowWidth;
			int windowHeight = App.Settings.Current.WindowHeight;
			int windowX = App.Settings.Current.WindowX;
			int windowY = App.Settings.Current.WindowY;
			bool flag = App.Settings.Current.SaveWindowSize && windowWidth > 0;
			bool flag2 = App.Settings.Current.SaveWindowPosition && windowX != -1;
			if (flag & flag2)
			{
				((Window)this).AppWindow.MoveAndResize(new RectInt32(windowX, windowY, windowWidth, windowHeight));
			}
			else if (flag)
			{
				((Window)this).AppWindow.Resize(new SizeInt32(windowWidth, windowHeight));
			}
			else if (flag2)
			{
				((Window)this).AppWindow.Move(new PointInt32(windowX, windowY));
			}
			((FrameworkElement)RootGrid).Loaded += (RoutedEventHandler)delegate
			{
				if (App.Settings.Current.AutoUpdateEnabled)
				{
					UpdateManager.CheckForUpdatesAsync(((Window)this).Content.XamlRoot, manualCheck: false);
				}
			};
			((UIElement)RootGrid).AddHandler(UIElement.PointerReleasedEvent, (object)new PointerEventHandler(RootGrid_PointerReleased), true);
			((UIElement)RootGrid).AddHandler(UIElement.PointerPressedEvent, (object)new PointerEventHandler(RootGrid_PointerPressed), true);
			((UIElement)RootGrid).AddHandler(UIElement.PointerPressedEvent, (object)(PointerEventHandler)delegate(object s, PointerRoutedEventArgs e)
			{
				if (_isUpNextPanelOpen)
				{
					object originalSource = ((RoutedEventArgs)e).OriginalSource;
					DependencyObject val3 = originalSource as DependencyObject;
					bool flag3 = false;
					while (val3 != (DependencyObject)null)
					{
						if (val3 == (DependencyObject)UpNextPanel || val3 == (DependencyObject)UpNextToggleBtn)
						{
							flag3 = true;
							break;
						}
						val3 = VisualTreeHelper.GetParent(val3);
					}
					if (!flag3)
					{
						_isUpNextPanelOpen = false;
						UpNextTransform.Y = 520.0;
						((UIElement)UpNextPanel).Visibility = Visibility.Collapsed;
					}
				}
			}, true);
			((UIElement)RootGrid).PreviewKeyDown += (KeyEventHandler)delegate(object s, KeyRoutedEventArgs e)
			{
				// Year in review ouvert : les touches servent a naviguer dans le bilan (pas de lecture/pause ni de changement de titre).
				if (_yearInReviewOpen) return;
				if (_lyricsEditorOpen) return;
				object focusedElement = FocusManager.GetFocusedElement(((Window)this).Content.XamlRoot);
				bool isTextInput = focusedElement is TextBox || focusedElement is PasswordBox || focusedElement is AutoSuggestBox || focusedElement is RichEditBox || focusedElement is NumberBox;

				if (_lyricsOverlayOpen && !isTextInput)
				{
					if ((int)e.Key == 27) // Escape
					{
						e.Handled = true;
						CloseLyricsOverlay();
						return;
					}
					if ((int)e.Key == 219 || (int)e.Key == 189 || (int)e.Key == 109) // [ or - or NumPad -
					{
						e.Handled = true;
						AdjustLyricsOffset(0.5);
						return;
					}
					if ((int)e.Key == 221 || (int)e.Key == 187 || (int)e.Key == 107) // ] or + or NumPad +
					{
						e.Handled = true;
						AdjustLyricsOffset(-0.5);
						return;
					}
					if ((int)e.Key == 48 || (int)e.Key == 96) // 0 or NumPad 0
					{
						e.Handled = true;
						ResetLyricsOffset();
						return;
					}
				}

				bool isCtrlDown = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
				bool isAltDown = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu) & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;

				if ((int)e.Key == 32 && !isTextInput && !isCtrlDown && !isAltDown) // Space
				{
					e.Handled = true;
					PlayPauseButton_Click(this, new RoutedEventArgs());
				}
				else if ((int)e.Key == 37 && !isTextInput && !isAltDown) // Left Arrow
				{
					e.Handled = true;
					if (isCtrlDown)
					{
						PrevButton_Click(this, new RoutedEventArgs());
					}
					else
					{
						SeekRelative(-5.0);
					}
				}
				else if ((int)e.Key == 39 && !isTextInput && !isAltDown) // Right Arrow
				{
					e.Handled = true;
					if (isCtrlDown)
					{
						NextButton_Click(this, new RoutedEventArgs());
					}
					else
					{
						SeekRelative(5.0);
					}
				}
			};
			((FrameworkElement)RootNav).Loaded += (RoutedEventHandler)delegate
			{
				InitTaskbarThumbnailButtons();
			};
			Strings.Current.PropertyChanged += delegate
			{
				object settingsItem = RootNav.SettingsItem;
				NavigationViewItem val3 = settingsItem as NavigationViewItem;
				if (val3 != null)
				{
					((ContentControl)val3).Content = Strings.Current.CS_Settings;
				}
			};
			((Window)this).Title = "Resona";
			try
			{
				string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "icon.ico");
				if (File.Exists(iconPath))
				{
					((Window)this).AppWindow.SetIcon(iconPath);
				}
			}
			catch (Exception ex)
			{
				LogService.Write("Window", ex);
			}
			PointerEventHandler val2 = delegate(object s, PointerRoutedEventArgs e)
			{
				object originalSource = ((RoutedEventArgs)e).OriginalSource;
				FrameworkElement val3 = originalSource as FrameworkElement;
				if (val3 != (FrameworkElement)null && !(val3.DataContext is Track) && !(val3.DataContext is Playlist))
				{
					GlobalClickOutside?.Invoke();
				}
			};
			((Window)this).Content.AddHandler(UIElement.PointerPressedEvent, (object)val2, true);
			((UIElement)RootNav).AddHandler(UIElement.PointerPressedEvent, (object)val2, true);
			RootNav.ItemInvoked += delegate
			{
				GlobalClickOutside?.Invoke();
			};
			SetupMinSizeViaWin32();
			ApplyBackdrop();
			ApplyTitleBarTheme();
			RefreshNavCategories();
			ApplyLyricsButtonVisibility(); UpdatePlayerButtonsColor();
			UpdatePlaybackControlsCentering();
			((RangeBase)VolumeSlider).Value = App.Settings.Current.Volume;
			App.AudioEngine.SetUserVolume((float)(((RangeBase)VolumeSlider).Value / 100.0));
			_playbackMode = (PlaybackMode)Math.Clamp(App.Settings.Current.SavedPlaybackMode, 0, 3);
			AlbumsPage.ResetSessionCaches();
			ArtistsPage.ResetSessionCaches();
			GenresPage.ResetSessionCaches();
			FoldersPage.ResetSessionCaches();
			UpdateRepeatButtonVisual();
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				ApplyLyricsButtonVisibility(); UpdatePlayerButtonsColor();
				UpdateUpNextPanelVisibility();
				UpdateMiniPlayerButtonVisibility();
				UpdatePlayerBarButtonsVisibility();
			});
			((FrameworkElement)RootNav).SizeChanged += (SizeChangedEventHandler)delegate
			{
				UpdateGradientOverflowLayout();
			};
			RootNav.DisplayModeChanged += delegate
			{
				UpdateGradientOverflowLayout();
			};
			((FrameworkElement)RootNav).Loaded += (RoutedEventHandler)delegate
			{
				ResolveNavigationViewChromeElements();
				object settingsItem = RootNav.SettingsItem;
				NavigationViewItem val3 = settingsItem as NavigationViewItem;
				if (val3 != null)
				{
					((ContentControl)val3).Content = Strings.Current.CS_Settings;
				}
				UpdateGradientOverflowLayout();
				AnimateNavItemsText(RootNav.IsPaneOpen);
			};
			Strings.Current.PropertyChanged += delegate(object? _, PropertyChangedEventArgs e)
			{
				if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "IsFr")
				{
					RootNav.OpenPaneLength = (Strings.Current.IsFr ? 210 : 160);
				}
			};
			((FrameworkElement)PlayerBar).SizeChanged += (SizeChangedEventHandler)delegate
			{
				UpdateGradientOverflowLayout();
				UpdateNowPlayingTextMaxWidth();
			};
			((Window)this).SizeChanged += delegate
			{
				UpdateGradientOverflowLayout();
				UpdateNowPlayingTextMaxWidth();
				UpdateVolumeSliderWidth();
				UpdatePlaybackControlsCentering();
			};
			SetupPositionTimer();
			ProgressSlider.ThumbToolTipValueConverter = (IValueConverter)new SecondsToTimeStringConverter();
			if (MiniProgressSlider != (Slider)null)
			{
				MiniProgressSlider.ThumbToolTipValueConverter = (IValueConverter)new SecondsToTimeStringConverter();
			}
			((UIElement)ProgressSlider).PointerEntered += (PointerEventHandler)delegate
			{
				((UIElement)CustomProgressThumb).RenderTransformOrigin = new Point(0.5, 0.5);
				AnimationHelper.ApplyBouncyScale((UIElement)CustomProgressThumb, 1.25f);
				Brush background = ((Panel)CustomProgressFill).Background;
				SolidColorBrush val3 = background as SolidColorBrush;
				if (val3 != null)
				{
					Color color = val3.Color;
					((Panel)CustomProgressFill).Background = (Brush)new SolidColorBrush(Color.FromArgb(color.A, (byte)Math.Min(255, color.R + 40), (byte)Math.Min(255, color.G + 40), (byte)Math.Min(255, color.B + 40)));
				}
			};
			((UIElement)ProgressSlider).PointerExited += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)CustomProgressThumb, 1f);
				UpdatePlayerButtonsColor();
			};
			((UIElement)PlayPauseButton).PointerEntered += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)PlayPauseButton, 1.05f);
			};
			((UIElement)PlayPauseButton).PointerExited += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)PlayPauseButton, 1f);
			};
			((UIElement)PlayPauseButton).PointerPressed += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)PlayPauseButton, 0.95f);
			};
			((UIElement)PlayPauseButton).PointerReleased += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)PlayPauseButton, 1.05f);
			};
			((UIElement)NowPlayingCoverBorder).PointerEntered += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)NowPlayingCoverBorder, 1.05f);
			};
			((UIElement)NowPlayingCoverBorder).PointerExited += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)NowPlayingCoverBorder, 1f);
			};
			((UIElement)NowPlayingCoverBorder).PointerPressed += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)NowPlayingCoverBorder, 0.95f);
			};
			((UIElement)NowPlayingCoverBorder).PointerReleased += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)NowPlayingCoverBorder, 1.05f);
			};
			((UIElement)PrevButton).PointerEntered += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)PrevButton, 1.05f);
			};
			((UIElement)PrevButton).PointerExited += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)PrevButton, 1f);
			};
			((UIElement)PrevButton).PointerPressed += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)PrevButton, 0.95f);
			};
			((UIElement)PrevButton).PointerReleased += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)PrevButton, 1.05f);
			};
			((UIElement)NextButton).PointerEntered += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)NextButton, 1.05f);
			};
			((UIElement)NextButton).PointerExited += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)NextButton, 1f);
			};
			((UIElement)NextButton).PointerPressed += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)NextButton, 0.95f);
			};
			((UIElement)NextButton).PointerReleased += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)NextButton, 1.05f);
			};
			AttachRepeatLongPress();   // appui long : menu des modes de lecture (MainWindow.RepeatMenu.cs)
			AttachCenterCoverMenu();   // clic droit sur la grosse cover (MainWindow.TrackMenu.cs)
			AttachProgressRowAdapt();   // la barre de lecture s'etire / se retracte en douceur apres un changement de son (MainWindow.TrackTransition.cs)
			((UIElement)RepeatButton).PointerEntered += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)RepeatButton, 1.05f);
			};
			((UIElement)RepeatButton).PointerExited += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)RepeatButton, 1f);
			};
			((UIElement)RepeatButton).PointerPressed += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)RepeatButton, 0.95f);
			};
			((UIElement)RepeatButton).PointerReleased += (PointerEventHandler)delegate
			{
				AnimationHelper.ApplyBouncyScale((UIElement)RepeatButton, 1.05f);
			};
			((UIElement)PlayPauseButton).PointerEntered += (PointerEventHandler)delegate
			{
				((UIElement)PlayPauseButton).Opacity = 0.85;
			};
			((UIElement)PlayPauseButton).PointerExited += (PointerEventHandler)delegate
			{
				((UIElement)PlayPauseButton).Opacity = 1.0;
			};
			((UIElement)PlayPauseButton).PointerPressed += (PointerEventHandler)delegate
			{
				((UIElement)PlayPauseButton).Opacity = 0.7;
			};
			((UIElement)PlayPauseButton).PointerReleased += (PointerEventHandler)delegate
			{
				((UIElement)PlayPauseButton).Opacity = 0.85;
			};
			((UIElement)ProgressSlider).AddHandler(UIElement.PointerPressedEvent, (object)new PointerEventHandler(ProgressSlider_PointerPressed), true);
			((UIElement)ProgressSlider).AddHandler(UIElement.PointerReleasedEvent, (object)new PointerEventHandler(ProgressSlider_PointerReleased), true);
			((UIElement)ProgressSlider).AddHandler(UIElement.PointerMovedEvent, (object)new PointerEventHandler(ProgressSlider_PointerMoved), true);
			if (MiniProgressSlider != (Slider)null)
			{
				((UIElement)MiniProgressSlider).AddHandler(UIElement.PointerPressedEvent, (object)new PointerEventHandler(ProgressSlider_PointerPressed), true);
				((UIElement)MiniProgressSlider).AddHandler(UIElement.PointerReleasedEvent, (object)new PointerEventHandler(ProgressSlider_PointerReleased), true);
				((UIElement)MiniProgressSlider).AddHandler(UIElement.PointerMovedEvent, (object)new PointerEventHandler(ProgressSlider_PointerMoved), true);
			}
			App.AudioEngine.PlaybackStopped += AudioEngine_PlaybackStopped;
			InitTogether();
			if (!App.Settings.Current.HasCompletedOnboarding)
			{
				ShowOnboarding();
				return;
			}
			((FrameworkElement)RootNav).Loaded += new RoutedEventHandler(OnRootNavFirstLoaded);
			RootNav.SelectedItem = NavLibrary;
			_libraryPageInstance = new LibraryPage();
			((ContentControl)ContentFrame).Content = _libraryPageInstance;
			LoadLibraryThenPreloadSettings();
		}

		private void OnRootNavFirstLoaded(object sender, RoutedEventArgs e)
		{
			((FrameworkElement)RootNav).Loaded -= new RoutedEventHandler(OnRootNavFirstLoaded);
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueuePriority)(-10), (DispatcherQueueHandler)delegate
			{
				((UIElement)RootNav).Opacity = 1.0;
				Storyboard val = new Storyboard();
				DoubleAnimation val2 = new DoubleAnimation
				{
					From = 0.0,
					To = 1.0,
					Duration = TimeSpan.FromMilliseconds(200.0),
					EasingFunction = (EasingFunctionBase)new CubicEase
					{
						EasingMode = EasingMode.EaseOut
					}
				};
				Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)RootGrid);
				Storyboard.SetTargetProperty((Timeline)(object)val2, "Opacity");
				val.Children.Add((Timeline)(object)val2);
				val.Begin();
			});
		}

		private async Task LoadLibraryThenPreloadSettings()
		{
			await LoadLibraryFromCacheAsync();
			PreloadSettingsPageInBackground();
		}

		private void PreloadSettingsPageInBackground()
		{
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueuePriority)(-10), (DispatcherQueueHandler)delegate
			{
				((UIElement)SettingsContainer).Opacity = 0.0;
				((UIElement)SettingsContainer).Visibility = Visibility.Visible;
				((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueuePriority)(-10), (DispatcherQueueHandler)delegate
				{
					((UIElement)SettingsContainer).Visibility = Visibility.Collapsed;
					((UIElement)SettingsContainer).Opacity = 1.0;
				});
			});
		}

		private void ShowOnboarding()
		{
			((UIElement)ContentFrame).Visibility = Visibility.Collapsed;
			((UIElement)OnboardingFrame).Visibility = Visibility.Visible;
			((UIElement)OnboardingFrame).Opacity = 0.0;
			OnboardingFrame.Navigate(typeof(OnboardingPage));
			((UIElement)RootGrid).Opacity = 1.0;
			Storyboard val = new Storyboard();
			DoubleAnimation val2 = new DoubleAnimation
			{
				From = 0.0,
				To = 1.0,
				Duration = TimeSpan.FromMilliseconds(400.0),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseOut
				}
			};
			Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)OnboardingFrame);
			Storyboard.SetTargetProperty((Timeline)(object)val2, "Opacity");
			val.Children.Add((Timeline)(object)val2);
			val.Begin();
			if (!(((ContentControl)OnboardingFrame).Content is OnboardingPage onboardingPage))
			{
				return;
			}
			onboardingPage.OnboardingCompleted += async delegate
			{
				Storyboard sbOut = new Storyboard();
				DoubleAnimation fadeOut = new DoubleAnimation
				{
					From = 1.0,
					To = 0.0,
					Duration = TimeSpan.FromMilliseconds(300.0),
					EasingFunction = (EasingFunctionBase)new CubicEase
					{
						EasingMode = EasingMode.EaseIn
					}
				};
				Storyboard.SetTarget((Timeline)(object)fadeOut, (DependencyObject)OnboardingFrame);
				Storyboard.SetTargetProperty((Timeline)(object)fadeOut, "Opacity");
				sbOut.Children.Add((Timeline)(object)fadeOut);
				TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>();
				((Timeline)sbOut).Completed += delegate
				{
					tcs.SetResult(result: true);
				};
				sbOut.Begin();
				await tcs.Task;
				((UIElement)OnboardingFrame).Visibility = Visibility.Collapsed;
				((UIElement)RootNav).Opacity = 1.0;
				((UIElement)ContentFrame).Opacity = 0.0;
				((UIElement)ContentFrame).Visibility = Visibility.Visible;
				RootNav.SelectedItem = NavLibrary;
				_libraryPageInstance = new LibraryPage();
				((ContentControl)ContentFrame).Content = _libraryPageInstance;
				Storyboard sbIn = new Storyboard();
				DoubleAnimation fadeInMain = new DoubleAnimation
				{
					From = 0.0,
					To = 1.0,
					Duration = TimeSpan.FromMilliseconds(400.0),
					EasingFunction = (EasingFunctionBase)new CubicEase
					{
						EasingMode = EasingMode.EaseOut
					}
				};
				Storyboard.SetTarget((Timeline)(object)fadeInMain, (DependencyObject)ContentFrame);
				Storyboard.SetTargetProperty((Timeline)(object)fadeInMain, "Opacity");
				sbIn.Children.Add((Timeline)(object)fadeInMain);
				sbIn.Begin();
				await LoadLibraryFromCacheAsync();
				PreloadSettingsPageInBackground();
			};
		}

		// Cache de la couleur moyenne par pochette (cle = chemin + date de modif) : evite de relire/decoder l'image
		// a chaque passage sur un son deja vu, ce qui allegeait deja l'enchainement rapide.
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Color?> _avgColorCache = new();
		// Calculs en cours : un son declenche plusieurs mises a jour de couleur presque en meme temps, elles partagent le meme calcul au lieu de decoder la pochette plusieurs fois en parallele.
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Color?>> _avgColorInflight = new();

		// En thème blanc uni, les brushes de texte/survol de l'application sont mutés en sombre (App.ApplyThemeResources) :
		// RequestedTheme=Dark seul ne suffit donc pas. On écrase localement ces ressources avec leurs valeurs
		// des thèmes sombres sur les zones à fond sombre (grande cover, mini lecteur, Up Next).
		private static readonly (string Key, byte A, byte R, byte G, byte B)[] DarkOverrideBrushes =
		{
			("TextFillColorPrimaryBrush", 255, 255, 255, 255),
			("TextFillColorSecondaryBrush", 200, 255, 255, 255),
			("TextFillColorTertiaryBrush", 160, 255, 255, 255),
			("TextFillColorDisabledBrush", 92, 255, 255, 255),
			("TextFillColorInverseBrush", 255, 0x1A, 0x1A, 0x1A),
			("ControlFillColorDefaultBrush", 15, 255, 255, 255),
			("ControlFillColorSecondaryBrush", 24, 255, 255, 255),
			("ControlFillColorTertiaryBrush", 8, 255, 255, 255),
			("ControlStrongStrokeColorDefaultBrush", 0x28, 255, 255, 255),
			("CardStrokeColorDefaultBrush", 0x28, 255, 255, 255),
			("DividerStrokeColorDefaultBrush", 0x28, 255, 255, 255),
			("ControlAltFillColorTertiaryBrush", 0x0A, 255, 255, 255),
			("ButtonForeground", 255, 255, 255, 255),
			("ButtonForegroundPointerOver", 255, 255, 255, 255),
			("ButtonForegroundPressed", 255, 255, 255, 255),
			("ButtonBackground", 24, 255, 255, 255),
			("ButtonBackgroundPointerOver", 20, 255, 255, 255),
			("ButtonBackgroundPressed", 15, 255, 255, 255),
			("PlayerButtonBackgroundPointerOver", 20, 255, 255, 255),
			("PlayerButtonBackgroundPressed", 15, 255, 255, 255),
			// (bordures de survol : déjà transparentes dans le XAML du lecteur)
			// (bordures "pressed" : idem)
			("ToggleSwitchForegroundPointerOver", 255, 255, 255, 255),
			("ToggleSwitchForegroundPressed", 255, 255, 255, 255),
			("ScrollBarThumbFill", 200, 255, 255, 255),
			("ScrollBarThumbBackgroundColor", 200, 255, 255, 255),
		};

		private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
		{
			// Ferme depuis le mini lecteur : on memorise sa taille, et on enregistre la taille/position de la
			// fenetre PRINCIPALE (pas celles du mini lecteur).
			if (_isMiniPlayerMode) SaveMiniPlayerSize(sync: true);
			if (App.Settings.Current.MinimizeToTrayOnClose)
			{
				args.Cancel = true;
				((Window)this).AppWindow.Hide();
				return;
			}
			bool saveWindowSize = App.Settings.Current.SaveWindowSize;
			bool saveWindowPosition = App.Settings.Current.SaveWindowPosition;
			if (saveWindowSize | saveWindowPosition)
			{
				if (saveWindowSize)
				{
					App.Settings.Current.WindowWidth = _isMiniPlayerMode ? _savedMainWindowWidth : ((Window)this).AppWindow.Size.Width;
					App.Settings.Current.WindowHeight = _isMiniPlayerMode ? _savedMainWindowHeight : ((Window)this).AppWindow.Size.Height;
				}
				if (saveWindowPosition)
				{
					App.Settings.Current.WindowX = _isMiniPlayerMode ? _savedMainWindowX : ((Window)this).AppWindow.Position.X;
					App.Settings.Current.WindowY = _isMiniPlayerMode ? _savedMainWindowY : ((Window)this).AppWindow.Position.Y;
				}
				App.Settings.SaveSync();
			}
			App.FolderWatcher?.Dispose();
		}

}
