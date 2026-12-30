namespace LingoLayer;

// Id follows a message as it moves. Revision changes on semantic edits, not position.
public sealed record Line(string Id, long Revision, string Scope, string Kind,
    string Speaker, string Text, string? Hint = null)
{
    // A single batch speaker is already printed in Text. Avoid duplicating it
    // in the UI or the outgoing message, but retain it for local term resolution.
    [System.Text.Json.Serialization.JsonIgnore] public string? GlossarySpeaker {get;init;}
}

// Keep this local. Only Body and Languages belong in a remote request.
public sealed record Prepared(string Id, string[] Languages, string Body, string[] Protected);
