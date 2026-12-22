using System.Globalization;
using System.Text;
using System.Windows;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Advising;
using Poe2Assistant.Core.Session;

namespace Poe2Assistant.App;

/// <summary>Full report: local advice, Claude report (streamed live), session history and AI cost.</summary>
public partial class AnalysisWindow : Window
{
    readonly Func<string?, Task> _askClaude;
    readonly StringBuilder _live = new();
    bool _streaming;

    public AnalysisWindow(Func<string?, Task> askClaude)
    {
        InitializeComponent();
        Themes.Attach(this);
        _askClaude = askClaude;
    }

    public void Stream(string delta)
    {
        if (!_streaming) { _streaming = true; _live.Clear(); }
        _live.Append(delta);
        Report.Text = "Claude is writing (searching current PoE2 sources as needed)…\n\n" + _live;
        Report.ScrollToEnd();
    }

    async void FullReport_Click(object sender, RoutedEventArgs e) => await Run(null);
    async void Ask_Click(object sender, RoutedEventArgs e) => await Run(string.IsNullOrWhiteSpace(Question.Text) ? null : Question.Text.Trim());

    public async Task Run(string? question)
    {
        FullReport.IsEnabled = Ask.IsEnabled = false;
        try { await _askClaude(question); }
        finally { FullReport.IsEnabled = Ask.IsEnabled = true; _streaming = false; }
    }

    public void Render(OverlayState s, SessionTracker session, DateTimeOffset now,
        IReadOnlyList<Poe2Assistant.Core.Agent.AgentNote>? agentNotes = null, string? agentStatus = null)
    {
        var t = now - session.Start;
        Status.Text = $"{s.AiStatus} · Claude this session: ${s.ClaudeSessionCostUsd.ToString("0.00", CultureInfo.InvariantCulture)}"
                      + $" · session {(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
        if (_streaming) return;
        var text = ReportText.Build(s, session, agentNotes, agentStatus);
        if (text != Report.Text) Report.Text = text; // same text every second: leave the reader's scroll and selection alone
    }
}
