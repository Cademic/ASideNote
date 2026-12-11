using Microsoft.EntityFrameworkCore;
using Moq;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Application.DTOs.Tags;
using ASideNote.Application.Interfaces;
using ASideNote.Application.Services;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Data;
using ASideNote.Infrastructure.Repositories;
using Xunit;

namespace ASideNote.Tests;

public sealed class TagServiceTests
{
    private static (TagService Service, AppDbContext Db, User A, User B) Create()
    {
        var db = TestSupport.NewDb();
        var a = TestSupport.NewUser();
        var b = TestSupport.NewUser();
        db.Users.AddRange(a, b);
        db.SaveChanges();
        var service = new TagService(new Repository<Tag>(db), new UnitOfWork(db), Mock.Of<IDbExceptionClassifier>());
        return (service, db, a, b);
    }

    private static Tag NewTag(Guid userId, string name) =>
        new() { Id = Guid.NewGuid(), UserId = userId, Name = name, CreatedAt = DateTime.UtcNow };

    [Fact]
    public async Task GetTags_ReturnsOnlyCurrentUsersTags()
    {
        var (service, db, a, b) = Create();
        db.Tags.AddRange(NewTag(a.Id, "mine"), NewTag(b.Id, "theirs"));
        db.SaveChanges();

        var result = await service.GetTagsAsync(a.Id);

        var tag = Assert.Single(result);
        Assert.Equal("mine", tag.Name);
    }

    [Fact]
    public async Task GetTags_NoteCount_OnlyCountsCurrentUsersNotes()
    {
        var (service, db, a, b) = Create();
        var tag = NewTag(a.Id, "mine");
        var ownNote = new Note { Id = Guid.NewGuid(), UserId = a.Id, Content = "", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        var foreignNote = new Note { Id = Guid.NewGuid(), UserId = b.Id, Content = "", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        db.Tags.Add(tag);
        db.Notes.AddRange(ownNote, foreignNote);
        db.NoteTags.AddRange(
            new NoteTag { NoteId = ownNote.Id, TagId = tag.Id },
            new NoteTag { NoteId = foreignNote.Id, TagId = tag.Id });
        db.SaveChanges();

        var result = await service.GetTagsAsync(a.Id);

        Assert.Equal(1, Assert.Single(result).NoteCount);
    }

    [Fact]
    public async Task CreateTag_SetsOwner()
    {
        var (service, db, a, _) = Create();

        var dto = await service.CreateTagAsync(a.Id, new CreateTagRequest { Name = "work", Color = "#fff" });

        var stored = await db.Tags.AsNoTracking().SingleAsync(t => t.Id == dto.Id);
        Assert.Equal(a.Id, stored.UserId);
    }

    [Fact]
    public async Task CreateTag_DuplicateNameForSameUser_ThrowsConflict()
    {
        var (service, _, a, _) = Create();
        await service.CreateTagAsync(a.Id, new CreateTagRequest { Name = "work" });

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateTagAsync(a.Id, new CreateTagRequest { Name = "work" }));
    }

    [Fact]
    public async Task CreateTag_SameNameForDifferentUser_IsAllowed()
    {
        var (service, db, a, b) = Create();
        await service.CreateTagAsync(a.Id, new CreateTagRequest { Name = "work" });

        var dto = await service.CreateTagAsync(b.Id, new CreateTagRequest { Name = "work" });

        Assert.Equal(2, await db.Tags.CountAsync(t => t.Name == "work"));
        Assert.Equal(b.Id, (await db.Tags.AsNoTracking().SingleAsync(t => t.Id == dto.Id)).UserId);
    }

    [Fact]
    public async Task DeleteTag_OtherUsersTag_ThrowsNotFound_AndKeepsTag()
    {
        var (service, db, a, b) = Create();
        var theirs = NewTag(b.Id, "theirs");
        db.Tags.Add(theirs);
        db.SaveChanges();

        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.DeleteTagAsync(a.Id, theirs.Id));

        Assert.True(await db.Tags.AnyAsync(t => t.Id == theirs.Id));
    }

    [Fact]
    public async Task DeleteTag_OwnTag_Removes()
    {
        var (service, db, a, _) = Create();
        var mine = NewTag(a.Id, "mine");
        db.Tags.Add(mine);
        db.SaveChanges();

        await service.DeleteTagAsync(a.Id, mine.Id);

        Assert.False(await db.Tags.AnyAsync(t => t.Id == mine.Id));
    }

    [Fact]
    public async Task EnsureOwnedTagIds_RejectsForeignOrUnknownIds()
    {
        var (service, db, a, b) = Create();
        var mine = NewTag(a.Id, "mine");
        var theirs = NewTag(b.Id, "theirs");
        db.Tags.AddRange(mine, theirs);
        db.SaveChanges();

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.EnsureOwnedTagIdsAsync(a.Id, new[] { mine.Id, theirs.Id }));
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            service.EnsureOwnedTagIdsAsync(a.Id, new[] { Guid.NewGuid() }));
    }

    [Fact]
    public async Task EnsureOwnedTagIds_AcceptsOwnIds_AndDeduplicates()
    {
        var (service, db, a, _) = Create();
        var mine = NewTag(a.Id, "mine");
        db.Tags.Add(mine);
        db.SaveChanges();

        var ids = await service.EnsureOwnedTagIdsAsync(a.Id, new[] { mine.Id, mine.Id });

        Assert.Equal(new[] { mine.Id }, ids);
        Assert.Empty(await service.EnsureOwnedTagIdsAsync(a.Id, Array.Empty<Guid>()));
    }
}
