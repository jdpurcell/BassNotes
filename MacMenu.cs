using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace BassNotes;

[SupportedOSPlatform("macos")]
static unsafe partial class MacMenu {
	private const string ObjC = "/usr/lib/libobjc.A.dylib";
	private static Action? onNewWindow;
	private static nint targetInstance;
	private static nint mainMenu;

	public static void Install(Action newWindow) {
		onNewWindow = newWindow;
		nint nsApp = MsgSend(GetClass("NSApplication"), Sel("sharedApplication"));
		if (nsApp == 0)
			return;

		nint target = CreateTarget();
		if (target == 0)
			return;

		mainMenu = MsgSend(MsgSend(GetClass("NSMenu"), Sel("alloc")), Sel("init"));

		// Application menu (macOS displays the app's bundle name as its title).
		nint appMenuItem = NewMenuItem("", 0, "");
		nint appMenu = NewMenu("BassNotes");
		nint quitItem = NewMenuItem("Quit BassNotes", Sel("terminate:"), "q");
		MsgSendVoid(quitItem, Sel("setTarget:"), nsApp);
		MsgSendVoid(appMenu, Sel("addItem:"), quitItem);
		MsgSendVoid(appMenuItem, Sel("setSubmenu:"), appMenu);
		MsgSendVoid(mainMenu, Sel("addItem:"), appMenuItem);

		// File menu.
		nint fileMenuItem = NewMenuItem("File", 0, "");
		nint fileMenu = NewMenu("File");
		nint newWindowItem = NewMenuItem("New Window", Sel("newWindow:"), "n");
		MsgSendVoid(newWindowItem, Sel("setTarget:"), target);
		MsgSendVoid(fileMenu, Sel("addItem:"), newWindowItem);
		MsgSendVoid(fileMenuItem, Sel("setSubmenu:"), fileMenu);
		MsgSendVoid(mainMenu, Sel("addItem:"), fileMenuItem);

		MsgSendVoid(nsApp, Sel("setMainMenu:"), mainMenu);
	}

	public static void Quit() {
		nint nsApp = MsgSend(GetClass("NSApplication"), Sel("sharedApplication"));
		if (nsApp != 0)
			MsgSendVoid(nsApp, Sel("terminate:"), 0);
	}

	private static nint CreateTarget() {
		if (targetInstance != 0)
			return targetInstance;

		nint cls = GetClass("BassNotesMenuTarget");
		if (cls == 0) {
			nint nsObject = GetClass("NSObject");
			cls = AllocateClassPair(nsObject, "BassNotesMenuTarget", 0);
			if (cls == 0)
				return 0;
			nint imp = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&OnNewWindow;
			AddMethod(cls, Sel("newWindow:"), imp, "v@:@");
			RegisterClassPair(cls);
		}

		targetInstance = MsgSend(MsgSend(cls, Sel("alloc")), Sel("init"));
		return targetInstance;
	}

	[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
	private static void OnNewWindow(nint self, nint cmd, nint sender) => onNewWindow?.Invoke();

	private static nint NewMenu(string title) =>
		MsgSend(MsgSend(GetClass("NSMenu"), Sel("alloc")), Sel("initWithTitle:"), NSString(title));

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
	private static partial void MsgSendVoid(nint receiver, nint selector, nint arg1);
}
