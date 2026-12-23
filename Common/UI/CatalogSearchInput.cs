using System.Text;

namespace MoonlitNeighbors.Common.UI
{
	// Catalog search text-entry ownership (#150). Pure logic,
	// no Terraria types, so the harness fixture can drive the
	// exact frame sequences the acceptance criteria name:
	// typing (including rebound shortcut keys) is consumed as
	// text while the search field owns entry, Escape is acted
	// on once per press (first press leaves text entry, holding
	// it does nothing further, a second press closes), and
	// ownership is handed back on blur, close and unload.
	public static class CatalogSearchInput
	{
		public const int MaxQueryLength = 40;

		// While search owns text entry, no gameplay shortcut
		// (browser toggle, inspect, or any rebound key) may
		// fire; the keystroke is text instead.
		public static bool ShortcutsAllowed(bool searchFocused) =>
			!searchFocused;

		// Text entry is owned only by an open, focused field.
		// Closing or unloading the panel therefore restores
		// normal input ownership by construction.
		public static bool OwnsTextEntry(bool panelOpen,
			bool searchFocused) => panelOpen && searchFocused;

		// The game's text path (Main.GetInputText) supplies
		// localized/IME text and paste; this only bounds the
		// result for the catalog: control characters from a
		// multi-line paste are dropped, everything else --
		// accents, CJK, punctuation, case -- is preserved.
		// Query changes stay plain string changes, so the
		// existing dirty tracking (#102) sees them as before.
		public static string SanitizeQuery(string text)
		{
			if (string.IsNullOrEmpty(text))
				return "";
			var kept = new StringBuilder(text.Length);
			foreach (char c in text)
			{
				if (char.IsControl(c))
					continue;
				kept.Append(c);
				if (kept.Length >= MaxQueryLength)
					break;
			}
			return kept.ToString();
		}

		public enum EscapeAction
		{
			None,
			LeaveTextEntry,
			ClosePanel,
		}

		// Edge-triggered Escape: feed every frame, including
		// frames where the panel is closed, so a press that
		// started before the panel opened (or before focus
		// changed) is consumed exactly once and holding the
		// key can never cascade leave-entry -> close.
		public sealed class EscapeGate
		{
			private bool wasDown;

			public EscapeAction Frame(bool escapeDown,
				bool searchFocused)
			{
				bool edge = escapeDown && !wasDown;
				wasDown = escapeDown;
				if (!edge)
					return EscapeAction.None;
				return searchFocused
					? EscapeAction.LeaveTextEntry
					: EscapeAction.ClosePanel;
			}
		}
	}
}
