namespace ArtGallery.Api.Repositories.Interfaces;

public interface ICategoryRepository
{
    Task<List<Guid>> GetExistingCategoryIds(List<Guid> incomingIds);
}