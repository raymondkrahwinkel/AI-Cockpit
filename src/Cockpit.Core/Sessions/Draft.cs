namespace Cockpit.Core.Sessions;

public sealed record Draft(string Text, IReadOnlyList<byte[]> Images, string? ReplyTo)
{
    public QueuedPrompt ToPrompt(string? outgoingText = null) =>
        new(outgoingText ?? Text, [.. Images.Select(png => ImageAttachment.FromBytes(png, "image/png"))], ReplyTo);
}
