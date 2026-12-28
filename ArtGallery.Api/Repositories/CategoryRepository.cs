using ArtGallery.Api.Data;
using ArtGallery.Api.Entities;
using ArtGallery.Api.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ArtGallery.Api.Repositories;

public class CategoryRepository : ICategoryRepository
{
    private readonly AppDbContext _context;

    public CategoryRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task<List<Category>> GetAllCategories()
    {
        return await _context.Categories
            .AsNoTracking()
            .OrderBy(category => category.Name)
            .ToListAsync();
    }

    public async Task<Category?> GetCategoryById(Guid id)
    {
        return await _context.Categories
            .FirstOrDefaultAsync(category => category.Id == id);
    }

    public async Task<Category?> GetCategoryBySlug(string slug)
    {
        return await _context.Categories
            .AsNoTracking()
            .FirstOrDefaultAsync(category => category.Slug == slug);
    }

    public async Task AddAsync(Category category)
    {
        await _context.Categories.AddAsync(category);
    }

    public void Delete(Category category)
    {
        _context.Categories.Remove(category);
    }

    public async Task<int> SaveChangesAsync()
    {
        return await _context.SaveChangesAsync();
    }

    public async Task<List<Guid>> GetExistingCategoryIds(List<Guid> incomingIds)
    {
        if (incomingIds == null || incomingIds.Count == 0)
            return new List<Guid>();

        return await _context.Categories
            .AsNoTracking()
            .Where(c => incomingIds.Contains(c.Id))
            .Select(c => c.Id)
            .ToListAsync();
    }
}