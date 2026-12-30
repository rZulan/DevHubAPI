namespace DevHub.Domain.Todos;

public sealed class TodoTaskAttachment
{
    private TodoTaskAttachment() { }

    public TodoTaskAttachment(Guid id, Guid taskId, string fileName, string contentType, byte[] content)
    {
        Id = id;
        TaskId = taskId;
        FileName = fileName;
        ContentType = contentType;
        Content = content;
        Size = content.Length;
    }

    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public byte[] Content { get; private set; } = [];
    public int Size { get; private set; }
}
