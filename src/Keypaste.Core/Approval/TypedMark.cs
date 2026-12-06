namespace Keypaste.Core.Approval;

/// <summary>That the person typed a field's value in keypaste's prompt at an agent's request, which that agent is then asked about every time (T-77).</summary>
/// <param name="Agent">The agent's name, or empty for an agent without one, which every agent without one then matches.</param>
/// <param name="Client">Who the prompt named as asking, sanitized when shown.</param>
/// <param name="On">The day it was typed, on this computer's calendar.</param>
public sealed record TypedMark(string Agent, string Client, DateOnly On);
