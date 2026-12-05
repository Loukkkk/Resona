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

	// Fenetre : barre de titre, fond (backdrop), taille minimale et messages Win32.
	public sealed partial class MainWindow
	{
		private void ApplyTitleBarTheme()
		{
			try
			{
				((Window)this).ExtendsContentIntoTitleBar = true;
				((Window)this).SetTitleBar((UIElement)AppTitleBar);
				ApplyNativeWindowBackgroundFix();
			}
			catch
			{
			}
		}

		[DllImport("dwmapi.dll")]
		private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

		[DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
		private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

		[DllImport("user32.dll", EntryPoint = "SetWindowLong")]
		private static extern nint SetWindowLong32(nint hWnd, int nIndex, nint dwNewLong);

		private static nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong)
		{
			if (IntPtr.Size == 8)
			{
				return SetWindowLongPtr64(hWnd, nIndex, dwNewLong);
			}
			return SetWindowLong32(hWnd, nIndex, dwNewLong);
		}

		[DllImport("user32.dll")]
		private static extern nint CallWindowProc(nint lpPrevWndFunc, nint hwnd, uint msg, nint wParam, nint lParam);

		private void SetupMinSizeViaWin32()
		{
			try
			{
				nint windowHandle = WindowNative.GetWindowHandle((object)this);
				_wndProcDelegate = CustomWndProc;
				_originalWndProc = SetWindowLongPtr(windowHandle, -4, Marshal.GetFunctionPointerForDelegate(_wndProcDelegate));
			}
			catch
			{
			}
		}

		private nint CustomWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
		{
			switch (msg)
			{
			case 36u:
			{
				MINMAXINFO structure = (MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(MINMAXINFO));
				if (_isMiniPlayerMode)
				{
					structure.ptMinTrackSize.X = 340;
					structure.ptMinTrackSize.Y = 600;
					// Removed ptMaxTrackSize to allow resizing larger
				}
				else
				{
					structure.ptMinTrackSize.X = 1200;
					structure.ptMinTrackSize.Y = 600;
				}
				Marshal.StructureToPtr(structure, lParam, fDeleteOld: true);
				break;
			}
			case 273u:
			{
				long num = ((IntPtr)wParam).ToInt64();
				uint num2 = (uint)((num >> 16) & 0xFFFF);
				uint num3 = (uint)(num & 0xFFFF);
				if (num2 != 6144)
				{
					break;
				}
				switch (num3)
				{
				case 100u:
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						PlayPauseButton_Click(null, null);
					});
					return IntPtr.Zero;
				case 101u:
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						PrevButton_Click(null, null);
					});
					return IntPtr.Zero;
				case 102u:
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						NextButton_Click(null, null);
					});
					return IntPtr.Zero;
				}
				break;
			}
			}
			return CallWindowProc(_originalWndProc, hwnd, msg, wParam, lParam);
		}

		private void ApplyNativeWindowBackgroundFix()
		{
			try
			{
				nint windowHandle = WindowNative.GetWindowHandle((object)this);
				ThemePreset themePreset = ThemePresets.Resolve(App.Settings.Current);
				string text = themePreset.BackgroundHex.TrimStart('#');
				byte b = Convert.ToByte(text.Substring(0, 2), 16);
				byte b2 = Convert.ToByte(text.Substring(2, 2), 16);
				byte b3 = Convert.ToByte(text.Substring(4, 2), 16);
				int value = (b3 << 16) | (b2 << 8) | b;
				int borderNone = unchecked((int)0xFFFFFFFE);
				DwmSetWindowAttribute(windowHandle, 34, ref borderNone, 4);
				DwmSetWindowAttribute(windowHandle, 35, ref value, 4);
			}
			catch
			{
			}
		}

		public void ApplyBackdrop()
		{
			// Theme saisonnier hors periode (ex. app laissee ouverte au changement de mois) : retour a Couleur unie.
			if (SeasonalThemes.EnforceSeason(App.Settings.Current))
			{
				_ = App.Settings.SaveAsync();
				App.ApplyThemeResources();
			}
			AppBackdropStyle appBackdropStyle = App.Settings.Current.Backdrop;
			try
			{
				((Window)this).SystemBackdrop = (SystemBackdrop)(appBackdropStyle switch
				{
					AppBackdropStyle.Mica => (object)new MicaBackdrop
					{
						Kind = MicaKind.BaseAlt
					}, 
					AppBackdropStyle.MicaAlt => (object)new MicaBackdrop
					{
						Kind = MicaKind.Base
					}, 
					AppBackdropStyle.Acrylic => (object)new DesktopAcrylicBackdrop(), 
					_ => null, 
				});
			}
			catch
			{
				((Window)this).SystemBackdrop = null;
				appBackdropStyle = AppBackdropStyle.Solid;
			}
			UpdateHalloweenDecorations();
			UpdateChristmasDecorations();
			bool flag = appBackdropStyle.IsSolidLike();
			SolidColorBrush val = new SolidColorBrush(Colors.Transparent);
			((Panel)RootGrid).Background = (Brush)((!flag) ? ((object)val) : ((Brush)Application.Current.Resources["AppDeepBackgroundBrush"]));
			if (flag)
			{
				if (_currentIndex >= 0)
				{
					UpdatePlayerBarColorAsync(_library[_currentIndex]);
				}
				else
				{
					((Panel)PlayerBar).Background = (Brush)Application.Current.Resources["AppSurfaceBrush"];
				}
			}
			else
			{
				((Panel)PlayerBar).Background = (Brush)val;
				((UIElement)PlayerGradientOverflow).Visibility = Visibility.Collapsed;
				((UIElement)PlayerGradientFadeLayer).Visibility = Visibility.Collapsed;
				ApplyGradientOverflowChrome(enabled: false);
			}
			ApplyCustomBackground();
			ApplyGrain();
			ApplyTitleBarButtonColors(flag);
		}

		private void ApplyTitleBarButtonColors(bool isSolid)
		{
			try
			{
				AppWindow appWindow = ((Window)this).AppWindow;
				AppWindowTitleBar val = ((appWindow != null) ? appWindow.TitleBar : null);
				if (val == (AppWindowTitleBar)null)
				{
					return;
				}
				Color value = Color.FromArgb((byte)0, (byte)0, (byte)0, (byte)0);
				ThemePreset themePreset = ThemePresets.Resolve(App.Settings.Current);
				Color val2 = ParseHexColor(themePreset.BackgroundHex);
				bool flag = val2.R >= 200 && val2.G >= 200 && val2.B >= 200;
				Color value2 = (flag ? Color.FromArgb(byte.MaxValue, (byte)26, (byte)26, (byte)26) : Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
				Color value3 = (flag ? Color.FromArgb((byte)150, (byte)26, (byte)26, (byte)26) : Color.FromArgb((byte)150, byte.MaxValue, byte.MaxValue, byte.MaxValue));
				val.BackgroundColor = value;
				val.InactiveBackgroundColor = value;
				val.ForegroundColor = value2;
				val.InactiveForegroundColor = value3;
				val.ButtonBackgroundColor = value;
				val.ButtonInactiveBackgroundColor = value;
				val.ButtonForegroundColor = value2;
				val.ButtonInactiveForegroundColor = value3;
				if (isSolid)
				{
					if (flag)
					{
						val.ButtonHoverBackgroundColor = Color.FromArgb(byte.MaxValue, (byte)214, (byte)214, (byte)214);
						val.ButtonPressedBackgroundColor = Color.FromArgb(byte.MaxValue, (byte)196, (byte)196, (byte)196);
						val.ButtonHoverForegroundColor = value2;
						val.ButtonPressedForegroundColor = value2;
					}
					else
					{
						Color value4 = Color.FromArgb(byte.MaxValue, (byte)Math.Min(255, val2.R + 40), (byte)Math.Min(255, val2.G + 40), (byte)Math.Min(255, val2.B + 40));
						Color value5 = Color.FromArgb(byte.MaxValue, (byte)Math.Max(0, val2.R - 30), (byte)Math.Max(0, val2.G - 30), (byte)Math.Max(0, val2.B - 30));
						val.ButtonHoverBackgroundColor = value4;
						val.ButtonPressedBackgroundColor = value5;
						val.ButtonHoverForegroundColor = Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
						val.ButtonPressedForegroundColor = Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
					}
				}
				else
				{
					val.ButtonHoverBackgroundColor = Color.FromArgb((byte)40, byte.MaxValue, byte.MaxValue, byte.MaxValue);
					val.ButtonPressedBackgroundColor = Color.FromArgb((byte)70, byte.MaxValue, byte.MaxValue, byte.MaxValue);
					val.ButtonHoverForegroundColor = Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
					val.ButtonPressedForegroundColor = Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
				}
			}
			catch
			{
			}
		}
	}
