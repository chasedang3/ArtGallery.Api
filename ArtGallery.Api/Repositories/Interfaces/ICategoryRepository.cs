using ArtGallery.Api.Entities;

namespace ArtGallery.Api.Repositories.Interfaces;

public interface ICategoryRepository
{
    Task<List<Category>> GetAllCategories();

    Task<Category?> GetCategoryById(Guid id);

    Task<Category?> GetCategoryBySlug(string slug);

    Task AddAsync(Category category);

    void Delete(Category category);

    Task<int> SaveChangesAsync();

    Task<List<Guid>> GetExistingCategoryIds(List<Guid> incomingIds);
}