using System.Runtime.InteropServices;
using System.Text;

namespace Groundwork.Platform.Windows.Tests;

/// <summary>Types physical keys through the keyboard layouts of Windows.</summary>
[TestClass]
public sealed partial class KeyboardLayoutTests
{
    private const int Shift = 0x100;
    private const int AltGr = 0x200;

    [TestMethod]
    [DataRow("00000409", "yz;-@", new[] { 0x15, 0x2c, 0x27, 0x0c, Shift | 0x03 }, DisplayName = "US")]
    [DataRow("00000407", "zyöß\"Ö", new[] { 0x15, 0x2c, 0x27, 0x0c, Shift | 0x03, Shift | 0x27 }, DisplayName = "German")]
    [DataRow("00000407", "@€", new[] { AltGr | 0x10, AltGr | 0x12 }, DisplayName = "German AltGr")]
    [DataRow("00000407", "éâ", new[] { 0x0d, 0x12, 0x29, 0x1e }, DisplayName = "German dead keys")]
    [DataRow("00000407", "´x´", new[] { 0x0d, 0x2d, 0x0d, 0x39 }, DisplayName = "German dead keys without a letter")]
    public void TypesTheCharactersOfTheLayout(string layoutName, string expected, int[] keys)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Keyboard layouts need Windows.");
        }

        using var layout = new Layout(layoutName);
        var input = new WindowsCharacterInput();
        input.Enable(true);
        var typed = new StringBuilder();
        foreach (var key in keys)
        {
            typed.Append(InputModeTests.Type(input, layout.Translate(key)));
        }

        Assert.AreEqual(expected, typed.ToString());
    }

    internal sealed class Layout : IDisposable
    {
        private readonly bool _loaded;

        internal Layout(string name)
        {
            var before = new nint[64];
            var count = GetKeyboardLayoutList(before.Length, before);
            Handle = LoadKeyboardLayout(name, 0x80); // KLF_NOTELLSHELL
            if (Handle == 0 || (Handle & 0xffff) != Convert.ToInt32(name, 16))
            {
                Assert.Inconclusive($"Windows did not load the keyboard layout {name}.");
            }

            _loaded = !before.AsSpan(0, count).Contains(Handle);
        }

        internal nint Handle { get; }

        internal uint VirtualKey(int scan) => MapVirtualKey((uint)scan, 3, Handle); // MAPVK_VSC_TO_VK_EX

        internal string Translate(int key)
        {
            var state = new byte[256];
            if ((key & Shift) != 0)
            {
                state[0x10] = 0x80;
            }

            if ((key & AltGr) != 0)
            {
                state[0x11] = state[0x12] = 0x80;
            }

            var units = new char[8];
            var count = ToUnicode(VirtualKey(key & 0xff), (uint)(key & 0xff), state, units, units.Length, 0, Handle);
            return count > 0 ? new string(units, 0, count) : ""; // A dead key is negative and stays in the layout.
        }

        public void Dispose()
        {
            if (_loaded)
            {
                UnloadKeyboardLayout(Handle);
            }
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int GetKeyboardLayoutList(int count, [Out] nint[] layouts);

    [LibraryImport("user32.dll", EntryPoint = "LoadKeyboardLayoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadKeyboardLayout(string name, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnloadKeyboardLayout(nint layout);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static partial uint MapVirtualKey(uint code, uint type, nint layout);

    [LibraryImport("user32.dll", EntryPoint = "ToUnicodeEx", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ToUnicode(uint key, uint scan, byte[] state, [Out] char[] units, int count, uint flags, nint layout);
}
