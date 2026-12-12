namespace ASideNote.Application.DTOs.Notes;

public sealed class BulkNoteRequest
{
    public List<Guid> NoteIds { get; set; } = new();
    public string Action { get; set; } = string.Empty; // delete | move
    public Guid? FolderId { get; set; }
}
