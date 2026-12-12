using FluentValidation.TestHelper;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Application.DTOs.Common;
using ASideNote.Application.DTOs.Notes;
using ASideNote.Application.Services;
using ASideNote.Application.Validators.Notes;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Repositories;
using Xunit;

namespace ASideNote.Tests;

public sealed class P2Wave1Tests
{
    // #16 paging clamp
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(50, 50)]
    [InlineData(100, 100)]
    [InlineData(100000, 100)]
    public void PaginationRequest_ClampsLimit(int requested, int expected)
    {
        var q = new NoteListQuery { Limit = requested };
        Assert.Equal(expected, q.Limit);
    }

    [Fact]
    public void PaginationRequest_ClampsPageToAtLeastOne()
    {
        Assert.Equal(1, new PaginationRequest { Page = 0 }.Page);
        Assert.Equal(1, new PaginationRequest { Page = int.MinValue }.Page);
    }

    // #16 bulk bounds
    [Fact]
    public void BulkNoteRequest_RejectsTooManyIds()
    {
        var v = new BulkNoteRequestValidator();
        var r = v.TestValidate(new BulkNoteRequest { Action = "delete", NoteIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToList() });
        r.ShouldHaveValidationErrorFor(x => x.NoteIds);
    }

    [Fact]
    public void BulkNoteRequest_RejectsEmptyGuid()
    {
        var v = new BulkNoteRequestValidator();
        var r = v.TestValidate(new BulkNoteRequest { Action = "delete", NoteIds = new() { Guid.NewGuid(), Guid.Empty } });
        r.ShouldHaveValidationErrorFor(x => x.NoteIds);
    }

    [Fact]
    public void BulkNoteRequest_AcceptsHundredIds()
    {
        var v = new BulkNoteRequestValidator();
        var r = v.TestValidate(new BulkNoteRequest { Action = "delete", NoteIds = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToList() });
        r.ShouldNotHaveValidationErrorFor(x => x.NoteIds);
    }

    // #9 ownership helpers
    private static (OwnershipService svc, Infrastructure.Data.AppDbContext db) NewOwnership()
    {
        var db = TestSupport.NewDb();
        return (new OwnershipService(new Repository<Folder>(db), new Repository<Project>(db), new Repository<ProjectMember>(db)), db);
    }

    [Fact]
    public async Task EnsureOwnedFolder_ForeignFolder_Is404_OwnFolderPasses_NullPasses()
    {
        var (svc, db) = NewOwnership();
        // Entity query filters hide rows whose owning user doesn't exist, so seed real users.
        var meUser = TestSupport.NewUser("me@example.com");
        var otherUser = TestSupport.NewUser("other@example.com");
        db.AddRange(meUser, otherUser);
        var me = meUser.Id;
        var other = otherUser.Id;
        var mine = new Folder { Id = Guid.NewGuid(), UserId = me, Name = "a" };
        var theirs = new Folder { Id = Guid.NewGuid(), UserId = other, Name = "b" };
        db.AddRange(mine, theirs);
        await db.SaveChangesAsync();

        await svc.EnsureOwnedFolderAsync(me, null);
        await svc.EnsureOwnedFolderAsync(me, mine.Id);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => svc.EnsureOwnedFolderAsync(me, theirs.Id));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => svc.EnsureOwnedFolderAsync(me, Guid.NewGuid()));
    }

    [Fact]
    public async Task EnsureProjectAccess_NonMember404_Viewer403_EditorAndOwnerPass()
    {
        var (svc, db) = NewOwnership();
        var users = new[] { "owner", "editor", "viewer", "stranger" }
            .Select(n => TestSupport.NewUser($"{n}@example.com")).ToArray();
        db.AddRange(users);
        var owner = users[0].Id;
        var editor = users[1].Id;
        var viewer = users[2].Id;
        var stranger = users[3].Id;
        var project = new Project { Id = Guid.NewGuid(), OwnerId = owner, Name = "p" };
        db.Add(project);
        db.AddRange(
            new ProjectMember { Id = Guid.NewGuid(), ProjectId = project.Id, UserId = editor, Role = "Editor" },
            new ProjectMember { Id = Guid.NewGuid(), ProjectId = project.Id, UserId = viewer, Role = "Viewer" });
        await db.SaveChangesAsync();

        await svc.EnsureProjectAccessAsync(owner, project.Id, requireEdit: true);
        await svc.EnsureProjectAccessAsync(editor, project.Id, requireEdit: true);
        await svc.EnsureProjectAccessAsync(viewer, project.Id, requireEdit: false);
        await Assert.ThrowsAsync<ForbiddenException>(() => svc.EnsureProjectAccessAsync(viewer, project.Id, requireEdit: true));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => svc.EnsureProjectAccessAsync(stranger, project.Id, requireEdit: false));
    }
}
