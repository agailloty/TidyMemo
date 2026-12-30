using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace TidyMemo.Views.Resources;

public sealed partial class LangFr : ResourceDictionary
{
    public LangFr() => AvaloniaXamlLoader.Load(this);
}
