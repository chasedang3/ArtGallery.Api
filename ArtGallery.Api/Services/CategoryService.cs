using ArtGallery.Api.DTOs;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Repositories.Interfaces;
using ArtGallery.Api.Services.Interfaces;
using System.Text.RegularExpressions;

namespace ArtGallery.Api.Services;

public class CategoryService : ICategoryService
{
    private readonly ICategoryRepository _categoryRepository;

    public CategoryService(ICategoryRepository categoryRepository)
    {
        _categoryRepository = categoryRepository;
    }

    public async Task<List<CategoryListDto>> GetAllCategories()
    {
        var categories = await _categoryRepository.GetAllCategories();
        return categories
            .Select(category => new CategoryListDto
            {
                Id = category.Id,
                Name = category.Name,
                Slug = category.Slug
            })
            .ToList();
    }

    public async Task<CategoryCreateResult> CreateCategory(CategoryCreateDto? dto)
    {
        if (dto is null || string.IsNullOrWhiteSpace(dto.Name))
        {
            return new CategoryCreateResult
            {
                Status = CategoryCreateStatus.InvalidInput,
                Error = "Category name is required"
            };
        }

        var name = dto.Name.Trim();
        var slug = GenerateSlug(dto.Name);
        var existingCategory = await _categoryRepository.GetCategoryBySlug(slug);

        if (existingCategory is not null)
        {
            return new CategoryCreateResult
            {
                Status = CategoryCreateStatus.DuplicateSlug,
                Error = "Category already exists"
            };
        }

        var category = new Category
        {
            Name = name,
            Slug = slug,
            CreatedAt = DateTime.UtcNow
        };

        await _categoryRepository.AddAsync(category);
        await _categoryRepository.SaveChangesAsync();

        return new CategoryCreateResult
        {
            Status = CategoryCreateStatus.Success,
            Category = category
        };
    }

    public async Task<CategoryDeleteResult> DeleteCategory(Guid id)
    {
        var category = await _categoryRepository.GetCategoryById(id);
        if (category is null)
        {
            return CategoryDeleteResult.NotFound;
        }

        _categoryRepository.Delete(category);
        await _categoryRepository.SaveChangesAsync();
        return CategoryDeleteResult.Success;
    }

    private static string GenerateSlug(string input)
    {
        var slug = input.ToLower().Trim();
        slug = Regex.Replace(slug, @"[^a-z0-9\s-]", "");
        slug = Regex.Replace(slug, @"\s+", "-");
        return slug;
    }
}

public enum CategoryCreateStatus
{
    Success,
    InvalidInput,
    DuplicateSlug
}

public sealed class CategoryCreateResult
{
    public CategoryCreateStatus Status { get; init; }
    public Category? Category { get; init; }
    public string? Error { get; init; }
}

public enum CategoryDeleteResult
{
    Success,
    NotFound
}

public sealed class CategoryListDto
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Slug { get; init; } = string.Empty;
}