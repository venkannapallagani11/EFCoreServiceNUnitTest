using EfCoreSpike.Api.Data;
using EfCoreSpike.Api.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Register DbContext — use SQLite for development, SQL Server for production
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "DataSource=efcorespike.db;Cache=Shared";

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(connectionString, sqlite =>
        // UseQuerySplittingBehavior must be chained onto the relational provider
        // (UseSqlite / UseSqlServer), NOT called on the base DbContextOptionsBuilder.
        // Split queries prevent cartesian explosion when using multiple Include()
        // on 20K-row tables.
        sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));

builder.Services.AddScoped<ProductService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();

    // Auto-create/migrate the database in dev
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
}

app.UseAuthorization();
app.MapControllers();
app.Run();
