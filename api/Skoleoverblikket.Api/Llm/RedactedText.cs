using System.Diagnostics.CodeAnalysis;

namespace Skoleoverblikket.Api.Llm;

/// <summary>
/// Text that has been through <see cref="PiiRedactor"/>. <see cref="LlmClient"/> accepts nothing else as input,
/// so a feature that forgets to redact doesn't compile. Only <see cref="Redactor"/> makes it from raw text.
/// </summary>
public sealed class RedactedText
{
	private RedactedText(string value) => Value = value;

	public string Value { get; }

	/// <summary>
	/// Returns a function that masks contact details and CPR numbers, and replaces the names. Build it once per
	/// request: the names are compiled into one pattern. <paramref name="anyCase"/>: see <see cref="PiiRedactor.NameReplacer"/>.
	/// </summary>
	public static Func<string, RedactedText> Redactor(IReadOnlyDictionary<string, string> replacementByName, bool anyCase = false)
	{
		var replaceNames = PiiRedactor.NameReplacer(replacementByName, anyCase);
		return text => new(replaceNames(PiiRedactor.MaskPatterns(PiiRedactor.Normalize(text))));
	}

	/// <summary>The separator isn't redacted, so it must be a constant; the build warns (CA1857) if it isn't.</summary>
	public static RedactedText Join([ConstantExpected] string separator, IEnumerable<RedactedText> parts) =>
		new(string.Join(separator, parts.Select(p => p.Value)));

	public IEnumerable<RedactedText> Lines(StringSplitOptions options = StringSplitOptions.None) =>
		Value.Split('\n', options).Select(line => new RedactedText(line));
}
