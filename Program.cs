using Aprillz.MewUI;

namespace BassNotes;

static class Program {
	[STAThread]
	public static void Main(string[] args) {
		if (OperatingSystem.IsWindows()) {
			Win32Platform.Register();
			Direct2DBackend.Register();
		}
		else if (OperatingSystem.IsMacOS()) {
			MacOSPlatform.Register();
			MewVGMacOSBackend.Register();
		}
		else {
			throw new PlatformNotSupportedException("BassNotes supports Windows and macOS.");
		}

		ThemeManager.Default = ThemeVariant.Dark;
		ThemeManager.DefaultDarkSeed = ThemeSeed.DefaultDark with { WindowBackground = Palette.Background };

		Application.Run(new MainWindow(args.FirstOrDefault()), () => {
			if (OperatingSystem.IsMacOS())
				MacMenu.Install(() => Application.Current.Dispatcher?.BeginInvoke(() => new MainWindow().Show()));
		});
	}
}
