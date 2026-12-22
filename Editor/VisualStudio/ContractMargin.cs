using System;
using System.ComponentModel.Composition;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using StreamJsonRpc;

namespace CODE.Framework.Services.Dsl.VisualStudio;

[Export(typeof(IWpfTextViewMarginProvider))]
[Name(nameof(ContractMargin))]
[MarginContainer(PredefinedMarginNames.Bottom)]
[ContentType("codecontract")]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class ContractMarginProvider : IWpfTextViewMarginProvider
{
    [Import]
    internal Client LanguageClient { get; set; }

    [Import]
    internal ITextDocumentFactoryService Documents { get; set; }

    public IWpfTextViewMargin CreateMargin(IWpfTextViewHost host, IWpfTextViewMargin container) =>
        Documents.TryGetTextDocument(host.TextView.TextBuffer, out var document) ? new ContractMargin(LanguageClient, document) : null;
}

internal sealed class ContractMargin : IWpfTextViewMargin
{
    private readonly Client _client;
    private readonly ITextDocument _document;
    private readonly StackPanel _panel = new();
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true,
        Visibility = Visibility.Collapsed,
        Height = 210,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new System.Windows.Media.FontFamily("Consolas")
    };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private CancellationTokenSource _pending;
    private bool _routes;
    private bool _disposed;

    public ContractMargin(Client client, ITextDocument document)
    {
        _client = client;
        _document = document;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        AddButton(buttons, "Generated C#", () => Show(false));
        AddButton(buttons, "REST operations", () => Show(true));
        AddButton(buttons, "Hide preview", Hide);
        AddButton(buttons, "Restart contract server", Restart);
        _panel.Children.Add(buttons);
        _panel.Children.Add(_preview);
        _document.TextBuffer.Changed += Changed;
        _timer.Tick += Refresh;
    }

    public FrameworkElement VisualElement => _panel;

    public double MarginSize => _panel.ActualHeight;

    public bool Enabled => !_disposed;

    public ITextViewMargin GetTextViewMargin(string name) => name == nameof(ContractMargin) ? this : null;

    private static void AddButton(Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(2) };
        button.Click += (_, _) => action();
        panel.Children.Add(button);
    }

    private void Show(bool routes)
    {
        _routes = routes;
        _preview.Visibility = Visibility.Visible;
        Schedule();
    }

    private void Hide()
    {
        _timer.Stop();
        _pending?.Cancel();
        _preview.Visibility = Visibility.Collapsed;
    }

    private async void Restart()
    {
        Hide();
        try
        {
            await _client.RestartAsync();
        }
        catch (Exception exception)
        {
            _preview.Visibility = Visibility.Visible;
            _preview.Text = $"Contract server restart failed ({exception.GetType().Name}). Check the .NET runtime and Visual Studio activity log.";
        }
    }

    private void Changed(object sender, TextContentChangedEventArgs args) => _panel.Dispatcher.BeginInvoke(new Action(Schedule));

    private void Schedule()
    {
        if (_disposed || _preview.Visibility != Visibility.Visible) return;
        _pending?.Cancel();
        _preview.Text = "Refreshing preview…";
        _timer.Stop();
        _timer.Start();
    }

    private async void Refresh(object sender, EventArgs args)
    {
        _timer.Stop();
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _pending = request;
        try
        {
            var rpc = _client.ConnectionRpc;
            if (rpc == null)
            {
                _preview.Text = "Contract server is starting. Select the preview again when ready.";
                return;
            }

            var parameters = new { textDocument = new { uri = new Uri(_document.FilePath).AbsoluteUri }, routes = _routes };
            var content = await rpc.InvokeWithParameterObjectAsync<string>("textDocument/contractPreview", parameters, request.Token);
            if (!request.IsCancellationRequested) _preview.Text = content;
        }
        catch (OperationCanceledException)
        {
            if (_pending == request && _preview.Visibility == Visibility.Visible) _preview.Text = "Preview request cancelled.";
        }
        catch (Exception exception) when (exception is RemoteInvocationException or ConnectionLostException or ObjectDisposedException)
        {
            if (_pending == request) _preview.Text = $"Contract preview unavailable ({exception.GetType().Name}).";
        }
        finally
        {
            if (_pending == request) _pending = null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _document.TextBuffer.Changed -= Changed;
        _timer.Tick -= Refresh;
        Hide();
    }
}
