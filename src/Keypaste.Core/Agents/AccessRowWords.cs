namespace Keypaste.Core.Agents;

/// <summary>Names the tool whose run an answer ends with.</summary>
public static class AccessRowWords
{
    extension(AccessRow row)
    {
        /// <summary>When it ends in words, or nothing where that says nothing.</summary>
        /// <param name="now">The time, whose offset is the person's.</param>
        /// <param name="runOf">The tool whose run it ends with by itself, or null for one that doesn't.</param>
        /// <returns>The words.</returns>
        public string EndWords(DateTimeOffset now, string? runOf = null) =>
            !row.IsGiven || row.FollowsUse || (row.End is null && row.Answer != AccessRule.Allow) ? string.Empty : AccessRow.EndWords(row.End, now, runOf ?? (row.EndsWithRunOf is { } agent ? AskWords.ToolName(agent) : null));
    }
}
