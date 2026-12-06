using System;
using System.Buffers;
using System.Numerics;
using System.Text;

namespace AutoExpedition;

/// <summary>
/// ImGui's InputText, InputTextWithHint and InputTextMultiline for a C# string, behaving as ImGui.NET 1.90's did.
///
/// Every text field in the plugin goes through here rather than through Hexa.NET.ImGui's own <c>ref string</c>
/// overloads, which differ from ImGui.NET's in two ways:
///
/// - Hexa passes ImGui the size it was given, not the size it allocated. Dear ImGui 1.93's InputTextEx sizes its edit
///   buffer from that and then copies the whole current string into it, so a value longer than the limit overruns
///   native memory when the field is clicked. The guard is an IM_ASSERT, compiled out of the HUD's cimgui.dll. The
///   shipped weight table has an effect cell of 425 bytes, edited through Catalogue.Room, 256.
/// - Hexa copies the edited text back into the string only when the call returns true, or, with EnterReturnsTrue,
///   when the field is left after an edit. With EnterReturnsTrue the string therefore stays as it was for as long as
///   the field has focus, though Dear ImGui writes the buffer on every keystroke. Catalogue.Written depends on getting
///   it every keystroke: it holds what is being typed so that a rebuild of the table's rows does not overwrite it.
///
/// Here, as in ImGui.NET, the buffer is the larger of the limit and the current text, each plus a terminator; ImGui is
/// told that size; and the string is replaced whenever the buffer's text changed, whatever the call returned. A value
/// longer than its limit can be shortened or edited in place but not lengthened.
///
/// The check that nothing bypasses this: <c>grep -n "ImGui.InputText" *.cs</c> finds only this file.
/// </summary>
internal static class StringInputText
{
    private delegate bool EditTextBuffer(ref byte buffer, nuint size);

    internal static bool InputText(string label, ref string text, uint limit,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None) =>
        Edit(ref text, limit, (ref byte buffer, nuint size) => ImGui.InputText(label, ref buffer, size, flags));

    internal static bool InputTextWithHint(string label, string hint, ref string text, uint limit,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None) =>
        Edit(ref text, limit,
            (ref byte buffer, nuint size) => ImGui.InputTextWithHint(label, hint, ref buffer, size, flags));

    internal static bool InputTextMultiline(string label, ref string text, uint limit, Vector2 boxSize,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None) =>
        Edit(ref text, limit,
            (ref byte buffer, nuint size) => ImGui.InputTextMultiline(label, ref buffer, size, boxSize, flags));

    private static bool Edit(ref string text, uint limit, EditTextBuffer edit)
    {
        text ??= "";

        var length = Encoding.UTF8.GetByteCount(text);
        var size = (int)Math.Max(limit + 1, (uint)length + 1);
        var buffer = ArrayPool<byte>.Shared.Rent(size);

        try
        {
            Encoding.UTF8.GetBytes(text, 0, text.Length, buffer, 0);
            Array.Clear(buffer, length, size - length);

            var result = edit(ref buffer[0], (nuint)size);

            var end = Array.IndexOf(buffer, (byte)0, 0, size);
            var edited = Encoding.UTF8.GetString(buffer, 0, end < 0 ? size : end);

            if (edited != text)
                text = edited;

            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
