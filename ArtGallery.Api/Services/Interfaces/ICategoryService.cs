using ArtGallery.Api.DTOs;
using ArtGallery.Api.Services;

namespace ArtGallery.Api.Services.Interfaces;

public interface ICategoryService
{
    Task<List<CategoryListDto>> GetAllCategories();

    Task<CategoryCreateResult> CreateCategory(CategoryCreateDto? dto);

    Task<CategoryDeleteResult> DeleteCategory(Guid id);
}