using System.Text.RegularExpressions;

// Token economy of an autonomous project (see ProjectDirector): Economy, Balanced or Quality. A profile only decides HOW MUCH each agent run is given and
// with which reasoning effort - never WHAT is checked: every acceptance criterion is always in the prompt of the task's agent and of its review (or, for a
// task whose own review is left to the final review, in the final review's prompt), every security check of Agent.RunAsync is unchanged, and tasks that
// write or run tests are kept.
//
//  - Reasoning effort: low for simple work, higher only where it is needed (complex tasks, the Architect, the final review) and one step higher for every
//    time a task was sent back. It is chosen among the efforts Codex offers for the MODEL SET ON THE AGENT (the existing model settings): an agent on
//    "Default" keeps Codex's own configuration, because an effort can only be given together with a model.
//  - Prompts: the requirements are cut to the parts that concern the task, dependency results to short summaries, the previous result of a correction to its
//    essentials; the complete project context is not sent again with every run.
//  - Answers: the Architect's plan and the agents' reports are asked to stay short (and the plan is stored cut to the profile's size).
//  - Reviews: the Project Manager does not create review-only tasks (each task is reviewed and the final review checks the whole); in Economy, a SIMPLE task
//    that was never sent back is not reviewed on its own - the final review checks its acceptance criteria instead.
public enum ExecutionProfile { Economy, Balanced, Quality }
public enum TaskComplexity { Simple, Normal, Complex }

public sealed record PromptLimits(int Requirements, int Dependency, int PreviousResult, int ReviewResult, int SummaryWords, int PlanWords, int PlanChars);

public static class ExecutionProfiles
{
    // The usual reasoning efforts of Codex, from the least to the most thinking. An effort a model offers under another name is never guessed at.
    private static readonly string[] Ladder = ["minimal", "low", "medium", "high", "xhigh"];

    public static PromptLimits Limits(ExecutionProfile p) => p switch
    {
        ExecutionProfile.Economy => new(1_500, 300, 1_500, 4_000, 80, 300, 4_000),
        ExecutionProfile.Quality => new(12_000, 1_500, 4_000, 12_000, 200, 1_200, 16_000),
        _ => new(4_000, 800, 3_000, 8_000, 120, 600, 8_000),
    };

    // The effort a role should get (before it is matched to what the model offers). role: architect | implement | review | final-review.
    public static string Target(ExecutionProfile p, string role, TaskComplexity complexity = TaskComplexity.Normal, int rounds = 0)
    {
        int level = (p, role) switch
        {
            (ExecutionProfile.Economy, "architect") => 2,
            (ExecutionProfile.Economy, "review") => 1,
            (ExecutionProfile.Economy, "final-review") => 2,
            (ExecutionProfile.Economy, _) => complexity == TaskComplexity.Complex ? 2 : 1,
            (ExecutionProfile.Quality, "implement") => complexity == TaskComplexity.Simple ? 2 : 3,
            (ExecutionProfile.Quality, _) => 3,
            (_, "architect") => 3,
            (_, "review") => 2,
            (_, "final-review") => 3,
            _ => complexity switch { TaskComplexity.Simple => 1, TaskComplexity.Complex => 3, _ => 2 },
        };
        if (role == "implement") level += Math.Min(Math.Max(rounds, 0), 2); // a correction gets more thought, never unlimited
        return Ladder[Math.Min(level, Ladder.Length - 1)];
    }

    // The effort among <available> that is closest to <target> (the lower one on a tie); null when the model offers none of the known efforts.
    public static string? Snap(string target, IReadOnlyList<string> available)
    {
        var want = Array.IndexOf(Ladder, target);
        return available.Where(e => Array.IndexOf(Ladder, e) >= 0)
            .OrderBy(e => Math.Abs(Array.IndexOf(Ladder, e) - want)).ThenBy(e => Array.IndexOf(Ladder, e))
            .FirstOrDefault();
    }

    // The agent as it should run for this role: the same agent with the profile's reasoning effort, when its model offers it. Otherwise unchanged.
    public static Agent ForRole(Agent agent, ExecutionProfile p, string role, IReadOnlyList<ModelOption>? models, TaskComplexity complexity = TaskComplexity.Normal, int rounds = 0)
    {
        if (agent.Model is null || models?.FirstOrDefault(m => m.Model == agent.Model) is not { } option) return agent;
        var effort = Snap(Target(p, role, complexity, rounds), option.Efforts);
        return effort is null || effort == agent.ReasoningEffort ? agent : agent.WithReasoningEffort(effort);
    }

    // Economy only: a simple task that was never sent back is reviewed by the final review, together with everything else.
    public static bool DeferReview(ExecutionProfile p, TaskItem t) => p == ExecutionProfile.Economy && t.Complexity == TaskComplexity.Simple && t.Rounds == 0;

    // ---- the parts of the requirements that concern a task ------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
        { "the", "and", "for", "with", "that", "this", "from", "into", "must", "should", "will", "have", "has", "are", "was", "were", "been", "each", "every", "when",
          "then", "than", "also", "only", "they", "them", "their", "there", "which", "what", "your", "you", "can", "not", "all", "any", "use", "used", "using" };

    private static HashSet<string> Words(string text) =>
        Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]{3,}").Select(m => m.Value).Where(w => !Stop.Contains(w)).Select(w => w.Length > 5 ? w[..5] : w).ToHashSet();

    // The requirements, or - when they are longer than <max> characters - their first paragraph and the paragraphs that share the most words with the task,
    // in their original order, with a note that they were shortened. Deterministic: the same task always gets the same text.
    public static string Excerpt(string requirements, string taskText, int max)
    {
        requirements = requirements.Trim();
        if (requirements.Length <= max) return requirements;
        var paragraphs = Regex.Split(requirements, @"\r?\n\s*\r?\n").Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (paragraphs.Count < 3) paragraphs = requirements.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList(); // one block: work line by line
        var task = Words(taskText);
        var ranked = paragraphs.Select((p, i) => (p, i, score: i == 0 ? int.MaxValue : Words(p).Count(task.Contains))).OrderByDescending(x => x.score).ThenBy(x => x.i).ToList();
        var chosen = new List<(string p, int i)>();
        var used = 0;
        foreach (var (p, i, score) in ranked)
        {
            if (score == 0 && i != 0) break;                     // nothing in common with the task
            var piece = p.Length > max ? p[..max] : p;
            if (used + piece.Length > max) continue;
            chosen.Add((piece, i));
            used += piece.Length + 2;
        }
        if (chosen.Count == 0) chosen.Add((requirements[..max], 0));
        return string.Join("\n\n", chosen.OrderBy(c => c.i).Select(c => c.p))
               + $"\n\n(The requirements were shortened to the parts that concern this task: {used:N0} of {requirements.Length:N0} characters. The acceptance criteria below are complete.)";
    }

    // A summary of <text> that fits in <max> characters: its first lines, cut at a line break where possible.
    public static string Summary(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "(no result recorded)";
        text = text.Trim();
        if (text.Length <= max) return text;
        var cut = text[..max];
        var lastBreak = cut.LastIndexOf('\n');
        return (lastBreak > max / 2 ? cut[..lastBreak] : cut).TrimEnd() + " … (shortened)";
    }

    // Tasks the Project Manager should not create in a project: work that only reviews, inspects or signs off other tasks (the reviews and the final review do
    // it). A task that writes, adds, fixes or tests something is never one of them.
    private static readonly Regex ReviewOnly = new(@"^\s*(final\s+|overall\s+|full\s+|project\s+|code\s+|peer\s+)*(review|re-review|inspect|inspection|audit|sign[\s-]?off|approve|approval|qa\b|quality\s+assurance|verify\s+(all|everything|the\s+(work|project|implementation))|check\s+(all|everything|the\s+(work|project|implementation)))", RegexOptions.IgnoreCase);
    private static readonly Regex Builds = new(@"\b(test|tests|testing|implement|write|add|fix|create|build|refactor|update|migrate)\b", RegexOptions.IgnoreCase);

    public static bool IsReviewOnly(string title, string description) => ReviewOnly.IsMatch(title) && !Builds.IsMatch(title) && !Regex.IsMatch(description, @"\b(write|add|create)\s+(the\s+)?tests?\b", RegexOptions.IgnoreCase);
}

// Tokens and estimated cost of a task or of a project phase (all its agent runs added up). An estimate, like every cost in the app.
public sealed class TaskCost
{
    public long Input { get; set; }
    public long Cached { get; set; }
    public long Output { get; set; }
    public double Credits { get; set; }
    public int Runs { get; set; }
    public int Unpriced { get; set; }          // runs whose cost could not be estimated (their tokens still count)
    public long EstimatedPrompt { get; set; }  // the APP's estimate of the prompts it sent (ContextBuilder.EstimateTokens of every run's prompt): never mixed with what Codex reported

    public void Add(StepRecord s)
    {
        if (s.Type != "agent") return;
        Runs++;
        EstimatedPrompt += ContextBuilder.EstimateTokens(s.Input ?? "");
        if (s.Usage is { } u) (Input, Cached, Output) = (Input + u.InputTokens, Cached + u.CachedInputTokens, Output + u.OutputTokens);
        if (s.Cost?.Credits is { } c) Credits += c; else if (s.Usage is not null || s.Status is "Completed" or "Interrupted") Unpriced++;
    }

    [System.Text.Json.Serialization.JsonIgnore] public bool Valid => EstimatedPrompt >= 0 && Input >= 0 && Cached >= 0 && Output >= 0 && Runs >= 0 && Unpriced >= 0 && double.IsFinite(Credits) && Credits >= 0;
}
