# EfCoreSpike — NUnit Service Layer Testing Spike

**Stack:** C# .NET 9 · ASP.NET Core Web API · EF Core 9 · NUnit 4 · Moq 4

---

## Spike Goal

Evaluate unit testing approaches for a service layer that uses **EF Core DbContext directly**
(no repository abstraction) and handles tables with **20K+ rows and 100 columns**.

---

## Solution Structure

```
EfCoreSpike.sln
├── EfCoreSpike.Api/                   # ASP.NET Core Web API (code under test)
│   ├── Data/
│   │   └── AppDbContext.cs            # DbContext with split-query + indexes
│   ├── Models/
│   │   ├── Product.cs                 # 100-column entity + projection DTOs
│   │   └── Order.cs                  # Order / OrderItem entities
│   ├── Services/
│   │   └── ProductService.cs          # Service under test (8 large-dataset patterns)
│   └── Program.cs
│
└── EfCoreSpike.Tests/                 # NUnit test project
    ├── Infrastructure/
    │   └── SqliteDbContextFactory.cs  # Shared SQLite in-memory factory
    └── Services/
        ├── ProductServiceMockTests.cs         # Approach 1 — Moq DbSet
        ├── ProductServiceSqliteTests.cs       # Approach 2 — SQLite in-memory
        └── ProductServiceLargeDatasetTests.cs # Large-dataset NUnit tests
```

---

## NuGet Packages

### EfCoreSpike.Api
| Package | Purpose |
|---------|---------|
| `Microsoft.EntityFrameworkCore` 9.x | Core ORM |
| `Microsoft.EntityFrameworkCore.Sqlite` 9.x | Dev / test database |
| `Microsoft.EntityFrameworkCore.SqlServer` 9.x | Production database |
| `Microsoft.EntityFrameworkCore.Design` 9.x | Migrations tooling |
| `Swashbuckle.AspNetCore` 7.x | Swagger / OpenAPI |

### EfCoreSpike.Tests
| Package | Purpose |
|---------|---------|
| `Microsoft.EntityFrameworkCore.Sqlite` 9.x | SQLite in-memory tests |
| `Microsoft.EntityFrameworkCore.InMemory` 9.x | Mock DbContext placeholder |
| `Microsoft.Data.Sqlite` 9.x | Shared SqliteConnection |
| `Moq` 4.x | DbSet mock shim |
| `NUnit` 4.x | Test framework |
| `NUnit3TestAdapter` 4.x | Visual Studio / dotnet test runner |
| `Microsoft.NET.Test.Sdk` 17.x | Test host |

---

## Running the Tests

```bash
# From the solution root
dotnet test EfCoreSpike.Tests --logger "console;verbosity=normal"

# Run only large-dataset tests
dotnet test EfCoreSpike.Tests --filter "FullyQualifiedName~LargeDataset"

# Run only mock-based tests
dotnet test EfCoreSpike.Tests --filter "FullyQualifiedName~Mock"

# Run only SQLite-based tests
dotnet test EfCoreSpike.Tests --filter "FullyQualifiedName~Sqlite"
```

---

## Test Files — What Each Covers

### `ProductServiceMockTests.cs` — Approach 1: Mock DbSet (Moq)
| Test | Acceptance Criterion |
|------|---------------------|
| `GetActiveProducts_ReturnsOnlyActiveProducts` | Evaluate mocking DbContext/DbSet |
| `GetActiveProducts_OrderedAlphabetically` | Sample test for a service method |
| `CreateProduct_CallsAddAndSaveChanges` | Interaction verification |
| `CreateProduct_NegativePrice_ThrowsBeforeTouchingDb` | Business rule — no DB call |
| `CreateProduct_ZeroPrice_ThrowsArgumentException` | Business rule |
| `DeactivateAsync_NotFound_ReturnsFalse` | Null-guard path |

### `ProductServiceSqliteTests.cs` — Approach 2: SQLite In-Memory
| Test | Acceptance Criterion |
|------|---------------------|
| `GetActiveProducts_ReturnsResultsOrderedByName` | Evaluate SQLite in-memory |
| `GetActiveProducts_OnlyActiveProductsReturned` | Example service-layer test |
| `GetSummaries_ProjectsOnlyRequestedColumns` | Column projection |
| `GetPaged_ReturnsCorrectPageAndSize` | Pagination |
| `CreateProduct_ValidInput_PersistsAndReturnsId` | Real persistence |
| `DeactivateAsync_ExistingProduct_SetsIsActiveFalse` | State change |
| `CreateProduct_DuplicateName_ThrowsDbUpdateException` | DB constraint enforcement |
| `DeactivateByCategory_UpdatesAllWithoutLoadingRows` | ExecuteUpdateAsync |

### `ProductServiceLargeDatasetTests.cs` — Large Dataset (20K+ rows)
| Test | Pattern |
|------|---------|
| `GetPaged_ReturnsCorrectPageSizeAndNoOverlap` | Skip/Take pagination |
| `GetPaged_LastPage_ReturnsRemainingItems` | Boundary condition |
| `GetSummaries_ProjectsOnlyFiveColumns` | SELECT projection |
| `GetSummaries_NullCategory_ReturnsAllActiveProducts` | No-filter path |
| `DeactivateByCategory_UpdatesAllInCategoryWithNoRowsLoaded` | ExecuteUpdateAsync |
| `ApplyDiscount_SetsDiscountOnAllInCategory` | ExecuteUpdateAsync |
| `GetById_CompiledQuery_ReturnsCorrectProduct` | EF.CompileAsyncQuery |
| `GetById_MissingId_ReturnsNull` | Compiled query null path |
| `ExportToCsv_StreamsAllActiveRows` | AsAsyncEnumerable streaming |
| `BulkCreate_InsertsAllProductsInChunks` | Chunked AddRange (500/batch) |

---

## Spike Verdict

| Criterion | Moq DbSet | SQLite In-Memory |
|-----------|-----------|-----------------|
| Query logic | ❌ Limited — hard to replicate EF LINQ | ✅ Full real SQL |
| DB constraints (unique, FK) | ❌ Not enforced | ✅ Enforced |
| Interaction verification | ✅ Strong — verify Add/Save calls | ❌ Cannot verify |
| ExecuteUpdateAsync / ExecuteDeleteAsync | ❌ Cannot mock | ✅ Works |
| Large dataset seeding | ❌ In-memory list only | ✅ Chunked 500-row batches |
| Test speed | ✅ Fast (no I/O) | ✅ Fast (in-process SQLite) |
| Setup complexity | ❌ High — async shim required | ✅ Low |

**Recommendation:** Use **SQLite in-memory** as the primary approach for all service-layer
tests. Use **Moq** only when you need to assert that a specific method was called
(e.g., verifying `SaveChangesAsync` is never reached for invalid input).

---

## Large-Dataset Patterns Applied in ProductService

1. `AsNoTracking()` — on every read-only query
2. `Skip / Take` — paginate all list queries
3. `Select` projection → DTO — never load all 100 columns unless needed
4. `AsAsyncEnumerable()` — stream large result sets without buffering
5. `AddRange + Chunk(500)` — batch bulk inserts; `ChangeTracker.Clear()` between chunks
6. `ExecuteUpdateAsync` — bulk UPDATE without loading rows (EF Core 7+)
7. `ExecuteDeleteAsync` — bulk DELETE without loading rows (EF Core 7+)
8. `EF.CompileAsyncQuery` — cached SQL for hot-path queries
