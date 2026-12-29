using System.Windows.Input;
using OmniDeck.App.Settings;
using OmniDeck.App.Shell;
using OmniDeck.Core.Data;
using OmniDeck.Core.Settings;

namespace OmniDeck.App.Assistant;

/// <summary>One request at a time that can be stopped. A new one ends the one before.</summary>
internal sealed class AssistantWork
{
    private CancellationTokenSource? _running;

    /// <summary>Raised when something begins or ends.</summary>
    public event Action? Changed;

    public bool IsRunning => _running is not null;

    public void Stop() => _running?.Cancel();

    /// <summary>Completes also when the work was stopped.</summary>
    public async Task RunAsync(Func<CancellationToken, Task> work)
    {
        Stop();
        using var mine = _running = new CancellationTokenSource();
        Changed?.Invoke();
        try
        {
            await work(mine.Token);
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            // The user stopped it, asked for something else, or closed the window.
        }
        finally
        {
            if (_running == mine)
            {
                _running = null;
                Changed?.Invoke();
            }
        }
    }
}

/// <summary>An answer, or what is happening instead. Its messages are made again when the language changes.</summary>
public sealed class AnswerRow(string site, Func<string> title) : ObservableObject
{
    private Func<string>? _state;

    /// <summary>For the coloured tile. Empty for an answer that belongs to no single platform.</summary>
    public string Site { get; } = site;
    public string Title => title();
    public string Text { get; private set; } = "";
    public string State => _state?.Invoke() ?? "";
    public bool IsProblem { get; private set; }
    public bool HasSite => Site.Length > 0;
    public bool HasText => Text.Length > 0;
    public bool HasState => _state is not null;

    /// <summary>The user has to do something on the page first. The buttons below appear then.</summary>
    public bool IsWaiting { get; private set; }
    public ICommand? GoOn { get; private set; }
    public ICommand? ShowColumn { get; private set; }
    public ICommand? CopyWords { get; private set; }

    /// <summary>A screen reader reads this for the entry in the list.</summary>
    public override string ToString() => Title;

    public void Say(Func<string>? state, bool isProblem = false)
    {
        (_state, IsProblem, IsWaiting) = (state, isProblem, false);
        Refresh();
    }

    /// <summary>Says what the user has to do, and offers what helps with it.</summary>
    internal void Wait(Func<string> steps, Action goOn, Action showColumn, Action copyWords)
    {
        (GoOn, ShowColumn, CopyWords) = (new RelayCommand(_ => goOn()), new RelayCommand(_ => showColumn()), new RelayCommand(_ => copyWords()));
        (_state, IsProblem, IsWaiting) = (steps, false, true);
        Refresh();
    }

    /// <summary>Shows a finished answer.</summary>
    internal void Answer(AiAnswer answer)
    {
        Text = answer.Text;
        Say(answer.IsComplete ? null : () => Texts.Get("Assistant.CutOff"));
    }

    /// <summary>Shows a failure and writes its kind, without any text, to the log.</summary>
    internal void Fail(AiException problem, AppLog log)
    {
        log.Write("assistant-failed", error: problem);
        Say(() => AiAccess.Explain(problem), isProblem: true);
    }

    /// <summary>All properties at once.</summary>
    public void Refresh() => Raise("");
}
