using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure;

public sealed class LedgerLensDbContext(DbContextOptions<LedgerLensDbContext> options) : DbContext(options);
