using ArtGallery.Api.Data;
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

    public async Task<List<Guid>> GetExistingCategoryIds(List<Guid> incomingIds)
    {
        if (incomingIds == null || incomingIds.Count == 0)
            return new List<Guid>();

        return await _context.Categories
            .Where(c => incomingIds.Contains(c.Id))
            .Select(c => c.Id)
            .ToListAsync();
    }
}