using Microsoft.EntityFrameworkCore;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Application.Interfaces;
using ASideNote.Core.Entities;
using ASideNote.Core.Interfaces;

namespace ASideNote.Application.Services;

public sealed class OwnershipService : IOwnershipService
{
    private readonly IRepository<Folder> _folderRepo;
    private readonly IRepository<Project> _projectRepo;
    private readonly IRepository<ProjectMember> _memberRepo;

    public OwnershipService(IRepository<Folder> folderRepo, IRepository<Project> projectRepo, IRepository<ProjectMember> memberRepo)
    {
        _folderRepo = folderRepo;
        _projectRepo = projectRepo;
        _memberRepo = memberRepo;
    }

    public async Task EnsureOwnedFolderAsync(Guid userId, Guid? folderId, CancellationToken cancellationToken = default)
    {
        if (folderId is null)
            return;
        var owned = await _folderRepo.Query()
            .AnyAsync(f => f.Id == folderId.Value && f.UserId == userId, cancellationToken);
        if (!owned)
            throw new KeyNotFoundException("Folder not found.");
    }

    public async Task EnsureProjectAccessAsync(Guid userId, Guid? projectId, bool requireEdit, CancellationToken cancellationToken = default)
    {
        if (projectId is null)
            return;
        var id = projectId.Value;

        var isOwner = await _projectRepo.Query()
            .AnyAsync(p => p.Id == id && p.OwnerId == userId, cancellationToken);
        if (isOwner)
            return;

        var role = await _memberRepo.Query()
            .Where(m => m.ProjectId == id && m.UserId == userId)
            .Select(m => m.Role)
            .FirstOrDefaultAsync(cancellationToken);
        if (role is null)
            throw new KeyNotFoundException("Project not found.");
        if (requireEdit && role is not ("Owner" or "Editor"))
            throw new ForbiddenException("You do not have permission to add items to this project.");
    }
}
