using System.Globalization;
using System.Windows;
using System.Windows.Markup;

namespace InvoiceSearch
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // WPF bindings format with en-US unless the language is set; display values in German (1.234,56 €).
            FrameworkElement.LanguageProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("de-DE")));
            base.OnStartup(e);
        }
    }

}
