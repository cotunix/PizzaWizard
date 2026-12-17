using Microsoft.EntityFrameworkCore;
using PizzaWizard.Models.Locations;
using PizzaWizard.Models.Menu;
using PizzaWizard.Models.Orders;
using PizzaWizard.Models.Promotions;

namespace PizzaWizard.Data;

public class PizzaWizardDbContext(DbContextOptions<PizzaWizardDbContext> options) : DbContext(options)
{
    public DbSet<Size> Sizes => Set<Size>();
    public DbSet<ToppingCategory> ToppingCategories => Set<ToppingCategory>();
    public DbSet<Topping> Toppings => Set<Topping>();
    public DbSet<PromoCode> PromoCodes => Set<PromoCode>();
    public DbSet<LocationTaxRate> LocationTaxRates => Set<LocationTaxRate>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLineItem> OrderLineItems => Set<OrderLineItem>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // ---- Menu ----
        b.Entity<Size>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(50);
            e.Property(x => x.Name).HasMaxLength(100);
        });

        b.Entity<ToppingCategory>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(50);
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasMany(x => x.Toppings).WithOne(x => x.Category).HasForeignKey(x => x.CategoryId);
        });

        b.Entity<Topping>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(50);
            e.Property(x => x.Name).HasMaxLength(100);
        });

        // ---- Promotions ----
        b.Entity<PromoCode>(e =>
        {
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(50);
            e.Property(x => x.DiscountType).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.ExclusivityGroup).HasMaxLength(50);
        });

        // ---- Tax ----
        b.Entity<LocationTaxRate>(e =>
        {
            e.ToTable("LocationTaxRates");
            e.HasKey(x => x.LocationId);
            e.Property(x => x.LocationId).HasMaxLength(50);
            e.Property(x => x.LocationName).HasMaxLength(100);
        });

        // ---- Orders ----
        b.Entity<Order>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.TipType).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.IdempotencyKey).HasMaxLength(100);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasMany(x => x.LineItems).WithOne(x => x.Order).HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.PromoCodes).WithOne(x => x.Order).HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OrderLineItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Size).WithMany().HasForeignKey(x => x.SizeId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Toppings).WithOne(x => x.LineItem).HasForeignKey(x => x.LineItemId)
                .OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("CK_OrderLineItem_Quantity", "\"Quantity\" >= 1"));
        });

        b.Entity<OrderLineItemTopping>(e =>
        {
            e.HasKey(x => new { x.LineItemId, x.ToppingId });
            e.HasOne(x => x.Topping).WithMany().HasForeignKey(x => x.ToppingId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<OrderPromoCode>(e =>
        {
            e.HasKey(x => new { x.OrderId, x.Code });
            e.HasOne(x => x.PromoCode).WithMany().HasForeignKey(x => x.Code).OnDelete(DeleteBehavior.Restrict);
        });

        Seed(b);
    }

    /// <summary>The restaurant's menu and promo codes from the spec.</summary>
    private static void Seed(ModelBuilder b)
    {
        b.Entity<Size>().HasData(
            new Size { Id = "small", Name = "Small", BasePriceCents = 500, SortOrder = 1 },
            new Size { Id = "medium", Name = "Medium", BasePriceCents = 700, SortOrder = 2 },
            new Size { Id = "large", Name = "Large", BasePriceCents = 1200, SortOrder = 3 });

        b.Entity<ToppingCategory>().HasData(
            new ToppingCategory { Id = "basic", Name = "Basic", PricePercentOfBase = 8m, SortOrder = 1 },
            new ToppingCategory { Id = "premium", Name = "Premium", PricePercentOfBase = 11m, SortOrder = 2 });

        b.Entity<Topping>().HasData(
            new Topping { Id = "pepperoni", Name = "Pepperoni", CategoryId = "basic" },
            new Topping { Id = "sausage", Name = "Sausage", CategoryId = "basic" },
            new Topping { Id = "extra-cheese", Name = "Extra cheese", CategoryId = "basic" },
            new Topping { Id = "onions", Name = "Onions", CategoryId = "basic" },
            new Topping { Id = "black-olives", Name = "Black olives", CategoryId = "basic" },
            new Topping { Id = "green-peppers", Name = "Green peppers", CategoryId = "basic" },
            new Topping { Id = "bacon", Name = "Bacon", CategoryId = "premium" },
            new Topping { Id = "chicken", Name = "Chicken", CategoryId = "premium" },
            new Topping { Id = "garlic", Name = "Garlic", CategoryId = "premium" },
            new Topping { Id = "artichoke-hearts", Name = "Artichoke hearts", CategoryId = "premium" },
            new Topping { Id = "sun-dried-tomatoes", Name = "Sun-dried tomatoes", CategoryId = "premium" },
            new Topping { Id = "pineapple", Name = "Pineapple", CategoryId = "premium" });

        b.Entity<LocationTaxRate>().HasData(
            new LocationTaxRate { LocationId = "main", LocationName = "PizzaWizard", TaxPercent = 6.5m });

        b.Entity<PromoCode>().HasData(
            new PromoCode
            {
                Code = "ILOVEPIZZA",
                Description = "10% off your order before tax",
                DiscountType = PromoDiscountType.PercentOff,
                DiscountPercent = 10m,
                ExclusivityGroup = "order-discount",
            },
            new PromoCode
            {
                Code = "SAVE5",
                Description = "$5 off orders over $20 before tax",
                DiscountType = PromoDiscountType.AmountOff,
                DiscountAmountCents = 500,
                MinimumSubtotalExclusiveCents = 2000,
                ExclusivityGroup = "order-discount",
            });
    }
}
