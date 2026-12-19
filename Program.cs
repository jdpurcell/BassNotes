using Aprillz.MewUI;
using Aprillz.MewUI.Controls;

namespace BassNotes;

static class Program {
	private static readonly Command NewWindowCommand = new("bassnotes.file.newWindow", "_New Window");
	private static readonly Command QuitCommand = new("bassnotes.app.quit", "_Quit");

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
			Application app = Application.Current;
			app.Commands.Register(NewWindowCommand, () => new MainWindow().Show());
			app.InputMap.Map(NewWindowCommand, new KeyGesture(Key.N, ModifierKeys.Primary));

			if (OperatingSystem.IsMacOS()) {
				app.Commands.Register(QuitCommand, MacNativeMenu.Quit);
				app.InputMap.Map(QuitCommand, new KeyGesture(Key.Q, ModifierKeys.Primary));

				new MacNativeMenu("BassNotes")
					.ApplicationMenu(new Menu(), includeServices: false)
					.Menu("File", new Menu().Item(NewWindowCommand))
					.Install();
			}
		});
	}
}
