using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;

namespace BassNotes;

/// <summary>
/// Reusable, NativeAOT-safe native macOS menu bar helper for MewUI 0.23.x, modeled after
/// MewUI's proposed <c>MacOSMainMenu</c> API. Driven directly by MewUI's <see cref="Menu"/>,
/// <see cref="MenuItem"/>, <see cref="Command"/>, <see cref="CommandRouter"/>, and <see cref="InputMap"/>.
/// </summary>
public sealed unsafe partial class MacNativeMenu(string applicationName) {
	private const string ObjC = "/usr/lib/libobjc.A.dylib";

	private const ulong ModNone = 0;
	private const ulong ModShift = 1UL << 17;
	private const ulong ModControl = 1UL << 18;
	private const ulong ModOption = 1UL << 19;
	private const ulong ModCommand = 1UL << 20;

	private readonly string _name = applicationName ?? throw new ArgumentNullException(nameof(applicationName));
	private Menu _applicationItems = new();
	private bool _includeServices = true;
	private readonly List<(string Title, Func<Window?, Menu?> Items, string? Setter)> _menus = [];
	private Action<nint>? _customize;

	private static nint _bridgeInstance;
	private static nint _mainMenuHandle;
	private static readonly Dictionary<nint, Func<Window?, Menu?>> MenuProviders = [];
	private static readonly Dictionary<nint, List<nint>> OwnedItemHandles = [];
	private static readonly Dictionary<nint, (Action Invoke, bool IsEnabled)> ItemState = [];

	/// <summary>Adds app-specific items such as About and Settings before Services, Hide and Quit.</summary>
	public MacNativeMenu ApplicationMenu(Menu items, bool includeServices = true) {
		ArgumentNullException.ThrowIfNull(items);
		_applicationItems = items;
		_includeServices = includeServices;
		return this;
	}

	/// <summary>Adds a top-level menu.</summary>
	public MacNativeMenu Menu(string title, Menu items) {
		ArgumentNullException.ThrowIfNull(items);
		return Menu(title, _ => items);
	}

	/// <summary>
	/// Supplies the menu for the active command-routing window, or null when no window is available.
	/// Returning null leaves the menu empty.
	/// </summary>
	public MacNativeMenu Menu(string title, Func<Window?, Menu?> items) {
		ArgumentNullException.ThrowIfNull(title);
		ArgumentNullException.ThrowIfNull(items);
		_menus.Add((title, items, null));
		return this;
	}

	/// <summary>Registers a menu with AppKit to list the application's windows.</summary>
	public MacNativeMenu WindowMenu(Menu? items = null, string title = "Window") {
		ArgumentNullException.ThrowIfNull(title);
		_menus.Add((title, _ => items, "setWindowsMenu:"));
		return this;
	}

	/// <summary>Registers the Help menu with AppKit.</summary>
	public MacNativeMenu HelpMenu(Menu items, string title = "Help") {
		ArgumentNullException.ThrowIfNull(items);
		ArgumentNullException.ThrowIfNull(title);
		_menus.Add((title, _ => items, "setHelpMenu:"));
		return this;
	}

	/// <summary>Runs on the UI thread after installation with the borrowed root <c>NSMenu</c> handle.</summary>
	public MacNativeMenu OnNativeMenuCreated(Action<nint> customize) {
		ArgumentNullException.ThrowIfNull(customize);
		_customize = customize;
		return this;
	}

	/// <summary>
	/// Configures AppKit menu defaults before launch. Call before <c>MacOSPlatform.Register()</c>.
	/// </summary>
	[SupportedOSPlatform("macos")]
	public static void ConfigureAppKitDefaults(
		bool allowFullScreenMenuItem = true,
		bool allowAutomaticWindowTabbing = false)
	{
		if (!allowFullScreenMenuItem) {
			nint defaults = MsgSend(GetClass("NSUserDefaults"), Sel("standardUserDefaults"));
			if (defaults != 0) {
				nint values = MsgSend(GetClass("NSMutableDictionary"), Sel("dictionary"));
				if (values != 0) {
					MsgSendVoidNintNint(values, Sel("setObject:forKey:"),
						NSString("NO"), NSString("NSFullScreenMenuItemEverywhere"));
					MsgSendVoid(defaults, Sel("registerDefaults:"), values);
				}
			}
		}

		if (!allowAutomaticWindowTabbing) {
			nint nsWindow = GetClass("NSWindow");
			if (nsWindow != 0)
				MsgSendVoidBool(nsWindow, Sel("setAllowsAutomaticWindowTabbing:"), false);
		}
	}

	/// <summary>Installs this menu bar as <c>NSApplication.mainMenu</c>.</summary>
	[SupportedOSPlatform("macos")]
	public void Install() {
		nint nsApp = MsgSend(GetClass("NSApplication"), Sel("sharedApplication"));
		if (nsApp == 0)
			return;

		nint bridge = EnsureBridge();
		if (bridge == 0)
			return;

		ClearInstalled(nsApp);

		_mainMenuHandle = NewMenu("", autoEnable: true);

		nint appSubmenu = AddTopMenu(_name, _ => _applicationItems, bridge);
		if (_applicationItems.Items.Count > 0)
			AddSeparator(appSubmenu);

		if (_includeServices) {
			nint services = NewMenu("Services", autoEnable: true);
			AddAppKitItem(appSubmenu, "Services", submenu: services);
			MsgSendVoid(nsApp, Sel("setServicesMenu:"), services);
			MsgSendVoidNoArg(services, Sel("release"));
			AddSeparator(appSubmenu);
		}

		AddAppKitItem(appSubmenu, $"Hide {_name}", "hide:", "h");
		AddAppKitItem(appSubmenu, "Hide Others", "hideOtherApplications:", "h", option: true);
		AddAppKitItem(appSubmenu, "Show All", "unhideAllApplications:");
		AddSeparator(appSubmenu);
		AddAppKitItem(appSubmenu, $"Quit {_name}", "terminate:", "q");

		foreach ((string title, Func<Window?, Menu?> items, string? setter) in _menus) {
			nint submenu = AddTopMenu(StripMnemonic(title), items, bridge);
			if (setter is not null)
				MsgSendVoid(nsApp, Sel(setter), submenu);
		}

		MsgSendVoid(nsApp, Sel("setMainMenu:"), _mainMenuHandle);
		_customize?.Invoke(_mainMenuHandle);
	}

	[SupportedOSPlatform("macos")]
	public static void Quit() {
		nint nsApp = MsgSend(GetClass("NSApplication"), Sel("sharedApplication"));
		if (nsApp != 0)
			MsgSendVoid(nsApp, Sel("terminate:"), 0);
	}

	private static void ClearInstalled(nint nsApp) {
		if (_mainMenuHandle == 0)
			return;

		MsgSendVoid(nsApp, Sel("setWindowsMenu:"), 0);
		MsgSendVoid(nsApp, Sel("setHelpMenu:"), 0);
		MsgSendVoid(nsApp, Sel("setServicesMenu:"), 0);
		MsgSendVoid(nsApp, Sel("setMainMenu:"), 0);

		foreach (nint submenu in MenuProviders.Keys)
			MsgSendVoid(submenu, Sel("setDelegate:"), 0);

		foreach (List<nint> handles in OwnedItemHandles.Values) {
			foreach (nint handle in handles)
				MsgSendVoidNoArg(handle, Sel("release"));
		}

		MsgSendVoidNoArg(_mainMenuHandle, Sel("release"));
		_mainMenuHandle = 0;
		MenuProviders.Clear();
		OwnedItemHandles.Clear();
		ItemState.Clear();
	}

	private static nint AddTopMenu(string title, Func<Window?, Menu?> provider, nint bridge) {
		// Let AppKit validate its own items (Services, Hide, Quit, Window list) while our target validates MewUI items.
		nint submenu = NewMenu(title, autoEnable: true);
		MsgSendVoid(submenu, Sel("setDelegate:"), bridge);

		MenuProviders[submenu] = provider;
		SyncSubmenu(submenu, provider);

		AddAppKitItem(_mainMenuHandle, title, submenu: submenu);
		MsgSendVoidNoArg(submenu, Sel("release"));
		return submenu;
	}

	private static void SyncSubmenu(nint nsMenu, Func<Window?, Menu?> provider) {
		if (OwnedItemHandles.TryGetValue(nsMenu, out List<nint>? previous)) {
			// Remove only MewUI-owned items so AppKit-injected items (Hide, Quit, Window list, etc.) stay intact.
			nint selMenu = Sel("menu");
			nint selRemoveItem = Sel("removeItem:");
			nint selRelease = Sel("release");
			foreach (nint oldHandle in previous) {
				ItemState.Remove(oldHandle);
				if (MsgSend(oldHandle, selMenu) == nsMenu)
					MsgSendVoid(nsMenu, selRemoveItem, oldHandle);
				MsgSendVoidNoArg(oldHandle, selRelease);
			}
			previous.Clear();
		}
		else {
			previous = [];
			OwnedItemHandles[nsMenu] = previous;
		}

		Window? activeWindow = ResolveActiveWindow();
		Menu? mewMenu = provider(activeWindow);
		if (mewMenu is null)
			return;

		CommandRouter? router = activeWindow?.CommandRouter
			?? (Application.IsRunning ? Application.Current.CommandRouter : null);
		CommandTarget target = router?.CaptureTarget() ?? default;

		PopulateMenu(nsMenu, mewMenu, activeWindow, router, target, previous);
	}

	private static void PopulateMenu(
		nint nsMenu,
		Menu mewMenu,
		Window? activeWindow,
		CommandRouter? router,
		CommandTarget target,
		List<nint> trackedHandles)
	{
		nint selInsertItem = Sel("insertItem:atIndex:");
		nint selSetEnabled = Sel("setEnabled:");
		nint selSetState = Sel("setState:");
		nint selSetTarget = Sel("setTarget:");
		nint selSetSubmenu = Sel("setSubmenu:");

		long insertIndex = 0;
		foreach (MenuEntry entry in mewMenu.Items) {
			if (entry is MenuSeparator) {
				nint sep = MsgSend(GetClass("NSMenuItem"), Sel("separatorItem"));
				MsgSend(sep, Sel("retain"));
				trackedHandles.Add(sep);
				MsgSendVoidNintLong(nsMenu, selInsertItem, sep, insertIndex++);
				continue;
			}

			if (entry is not MenuItem item)
				continue;

			string title = !string.IsNullOrEmpty(item.Text)
				? StripMnemonic(item.Text)
				: (item.Command?.Text ?? item.Command?.Id ?? string.Empty);

			if (item.SubMenu is not null) {
				nint parentItem = NewMenuItem(title, 0, "");
				nint childMenu = NewMenu(title, autoEnable: true);
				PopulateMenu(childMenu, item.SubMenu, activeWindow, router, target, trackedHandles);
				MsgSendVoidBool(parentItem, selSetEnabled, item.IsEnabled);
				MsgSendVoid(parentItem, selSetSubmenu, childMenu);
				MsgSendVoidNoArg(childMenu, Sel("release"));
				trackedHandles.Add(parentItem);
				MsgSendVoidNintLong(nsMenu, selInsertItem, parentItem, insertIndex++);
				continue;
			}

			nint nsItem = NewMenuItem(title, Sel("onMenuItem:"), "");
			MsgSendVoid(nsItem, selSetTarget, _bridgeInstance);

			bool enabled = false;
			if (item.Command is { } command) {
				enabled = item.IsEnabled && router?.CanExecute(command, target) == true;
				ApplyCommandShortcut(nsItem, command, activeWindow);
				ItemState[nsItem] = (() => {
					CommandRouter? activeRouter = ResolveActiveRouter();
					if (activeRouter is not null)
						_ = activeRouter.ExecuteAsync(command, activeRouter.CaptureTarget());
				}, enabled);
			}
			else {
				ItemState[nsItem] = (static () => { }, false);
			}

			trackedHandles.Add(nsItem);
			MsgSendVoidBool(nsItem, selSetEnabled, enabled);
			MsgSendVoidLong(nsItem, selSetState, (item.IsCheckable && item.IsChecked) ? 1 : 0);
			MsgSendVoidNintLong(nsMenu, selInsertItem, nsItem, insertIndex++);
		}
	}

	private static void AddSeparator(nint menu) =>
		MsgSendVoid(menu, Sel("addItem:"), MsgSend(GetClass("NSMenuItem"), Sel("separatorItem")));

	private static void AddAppKitItem(
		nint menu,
		string title,
		string? action = null,
		string key = "",
		nint submenu = 0,
		bool option = false)
	{
		nint item = NewMenuItem(title, action is null ? 0 : Sel(action), key);
		if (option)
			MsgSendVoidUlong(item, Sel("setKeyEquivalentModifierMask:"), ModCommand | ModOption);

		MsgSendVoid(menu, Sel("addItem:"), item);
		if (submenu != 0)
			MsgSendVoid(item, Sel("setSubmenu:"), submenu);

		MsgSendVoidNoArg(item, Sel("release"));
	}

	private static Window? ResolveActiveWindow() {
		if (!Application.IsRunning)
			return null;
		IReadOnlyList<Window> windows = Application.Current.AllWindows;
		for (int i = 0; i < windows.Count; i++) {
			if (windows[i].IsActive)
				return windows[i];
		}
		return windows.Count > 0 ? windows[^1] : null;
	}

	private static CommandRouter? ResolveActiveRouter() {
		if (!Application.IsRunning)
			return null;
		return ResolveActiveWindow()?.CommandRouter ?? Application.Current.CommandRouter;
	}

	private static void ApplyCommandShortcut(nint item, Command command, Window? activeWindow) {
		KeyGesture gesture = default;
		bool found = activeWindow?.InputMap.TryGetPrimaryGesture(command, out gesture) == true
			|| (Application.IsRunning && Application.Current.InputMap.TryGetPrimaryGesture(command, out gesture));

		if (found && TryMapKeyGesture(gesture, out string keyEquivalent, out ulong modifierMask)) {
			MsgSendVoid(item, Sel("setKeyEquivalent:"), NSString(keyEquivalent));
			MsgSendVoidUlong(item, Sel("setKeyEquivalentModifierMask:"), modifierMask);
		}
	}

	private static bool TryMapKeyGesture(KeyGesture gesture, out string keyEquivalent, out ulong modifierMask) {
		keyEquivalent = gesture.Key switch {
			>= Key.A and <= Key.Z => ((char)('a' + (gesture.Key - Key.A))).ToString(),
			>= Key.D0 and <= Key.D9 => ((char)('0' + (gesture.Key - Key.D0))).ToString(),
			>= Key.F1 and <= Key.F24 => ((char)(0xF704 + (gesture.Key - Key.F1))).ToString(),
			Key.Enter => "\r",
			Key.Tab => "\t",
			Key.Escape => "\u001B",
			Key.Space => " ",
			Key.Backspace => "\u0008",
			Key.Delete => "\uF728",
			Key.Up => "\uF700",
			Key.Down => "\uF701",
			Key.Left => "\uF702",
			Key.Right => "\uF703",
			Key.Home => "\uF729",
			Key.End => "\uF72B",
			Key.PageUp => "\uF72C",
			Key.PageDown => "\uF72D",
			Key.Equal => "=",
			Key.Minus => "-",
			Key.Comma => ",",
			Key.Period => ".",
			Key.Slash => "/",
			Key.BracketLeft => "[",
			Key.BracketRight => "]",
			Key.Backslash => "\\",
			Key.Semicolon => ";",
			Key.Quote => "'",
			Key.Backquote => "`",
			_ => ""
		};

		if (string.IsNullOrEmpty(keyEquivalent)) {
			modifierMask = ModNone;
			return false;
		}

		ulong mask = ModNone;
		if ((gesture.Modifiers & (ModifierKeys.Primary | ModifierKeys.Meta)) != 0)
			mask |= ModCommand;
		if ((gesture.Modifiers & ModifierKeys.Control) != 0)
			mask |= ModControl;
		if ((gesture.Modifiers & ModifierKeys.Alt) != 0)
			mask |= ModOption;
		if ((gesture.Modifiers & ModifierKeys.Shift) != 0)
			mask |= ModShift;

		modifierMask = mask;
		return true;
	}

	private static string StripMnemonic(string text) {
		if (string.IsNullOrEmpty(text) || !text.Contains('_'))
			return text;

		StringBuilder sb = new(text.Length);
		for (int i = 0; i < text.Length; i++) {
			if (text[i] == '_' && i + 1 < text.Length) {
				if (text[i + 1] == '_') {
					sb.Append('_');
					i++;
				}
				continue;
			}
			sb.Append(text[i]);
		}
		return sb.ToString();
	}

	private static nint EnsureBridge() {
		if (_bridgeInstance != 0)
			return _bridgeInstance;

		nint cls = GetClass("MewUIMacMenuBridge");
		if (cls == 0) {
			nint nsObject = GetClass("NSObject");
			cls = AllocateClassPair(nsObject, "MewUIMacMenuBridge", 0);
			if (cls == 0)
				return 0;

			nint onItemImp = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&OnMenuItem;
			nint validateImp = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, byte>)&OnValidateMenuItem;
			nint needsUpdateImp = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&OnMenuNeedsUpdate;
			AddMethod(cls, Sel("onMenuItem:"), onItemImp, "v@:@");
			AddMethod(cls, Sel("validateMenuItem:"), validateImp, "c@:@");
			AddMethod(cls, Sel("menuNeedsUpdate:"), needsUpdateImp, "v@:@");
			RegisterClassPair(cls);
		}

		_bridgeInstance = MsgSend(MsgSend(cls, Sel("alloc")), Sel("init"));
		return _bridgeInstance;
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	private static byte OnValidateMenuItem(nint self, nint cmd, nint sender) =>
		ItemState.TryGetValue(sender, out var state) && state.IsEnabled ? (byte)1 : (byte)0;

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	private static void OnMenuItem(nint self, nint cmd, nint sender) {
		if (!ItemState.TryGetValue(sender, out var state) || !state.IsEnabled)
			return;
		IDispatcher? dispatcher = Application.IsRunning ? Application.Current.Dispatcher : null;
		if (dispatcher is not null)
			dispatcher.BeginInvoke(state.Invoke);
		else
			state.Invoke();
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	private static void OnMenuNeedsUpdate(nint self, nint cmd, nint menu) {
		if (MenuProviders.TryGetValue(menu, out Func<Window?, Menu?>? provider))
			SyncSubmenu(menu, provider);
	}

	private static nint NewMenu(string title, bool autoEnable) {
		nint menu = MsgSend(MsgSend(GetClass("NSMenu"), Sel("alloc")), Sel("initWithTitle:"), NSString(title));
		MsgSendVoidBool(menu, Sel("setAutoenablesItems:"), autoEnable);
		return menu;
	}

	private static nint NewMenuItem(string title, nint action, string keyEquivalent) =>
		MsgSend(MsgSend(GetClass("NSMenuItem"), Sel("alloc")),
			Sel("initWithTitle:action:keyEquivalent:"),
			NSString(title), action, NSString(keyEquivalent));

	private static nint NSString(string value) =>
		MsgSend(GetClass("NSString"), Sel("stringWithUTF8String:"), value);

	[LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint GetClass(string name);

	[LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint Sel(string name);

	[LibraryImport(ObjC, EntryPoint = "objc_allocateClassPair", StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint AllocateClassPair(nint superclass, string name, nuint extraBytes);

	[LibraryImport(ObjC, EntryPoint = "objc_registerClassPair")]
	private static partial void RegisterClassPair(nint cls);

	[LibraryImport(ObjC, EntryPoint = "class_addMethod", StringMarshalling = StringMarshalling.Utf8)]
	[return: MarshalAs(UnmanagedType.U1)]
	private static partial bool AddMethod(nint cls, nint selector, nint imp, string types);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial nint MsgSend(nint receiver, nint selector);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial nint MsgSend(nint receiver, nint selector, nint arg1);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
	private static partial nint MsgSend(nint receiver, nint selector, string arg1);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial nint MsgSend(nint receiver, nint selector, nint arg1, nint arg2, nint arg3);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial void MsgSendVoidNoArg(nint receiver, nint selector);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial void MsgSendVoid(nint receiver, nint selector, nint arg1);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial void MsgSendVoidNintNint(nint receiver, nint selector, nint arg1, nint arg2);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial void MsgSendVoidNintLong(nint receiver, nint selector, nint arg1, long arg2);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial void MsgSendVoidBool(nint receiver, nint selector, [MarshalAs(UnmanagedType.U1)] bool arg1);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial void MsgSendVoidLong(nint receiver, nint selector, long arg1);

	[LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
	private static partial void MsgSendVoidUlong(nint receiver, nint selector, ulong arg1);
}
