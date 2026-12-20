using System.Windows.Markup;
using Aquitera.GameBooster.Core.Localization;

namespace Aquitera.GameBooster.UI;

/// <summary>XAML: <c>Text="{l:Tr 'Check for updates'}"</c>. Resolved once when the element is built (language changes apply after a restart).</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }

    public TrExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
