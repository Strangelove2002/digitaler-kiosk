using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data;

public class KioskDbContext : DbContext
{
    public KioskDbContext(DbContextOptions<KioskDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Article> Articles => Set<Article>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<DebtAdjustment> DebtAdjustments => Set<DebtAdjustment>();
    public DbSet<PurchasePriceChange> PurchasePriceHistory => Set<PurchasePriceChange>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<SupplierRequest> SupplierRequests => Set<SupplierRequest>();
    public DbSet<SupplierPayable> SupplierPayables => Set<SupplierPayable>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<Rating> Ratings => Set<Rating>();
    public DbSet<Wish> Wishes => Set<Wish>();
    public DbSet<WishLike> WishLikes => Set<WishLike>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<CommunityGoal> Goals => Set<CommunityGoal>();
    public DbSet<Poll> Polls => Set<Poll>();
    public DbSet<PollOption> PollOptions => Set<PollOption>();
    public DbSet<PollVote> PollVotes => Set<PollVote>();
    public DbSet<Post> Posts => Set<Post>();
    public DbSet<PostReaction> PostReactions => Set<PostReaction>();
    public DbSet<PongResult> PongResults => Set<PongResult>();
    public DbSet<TabletDevice> TabletDevices => Set<TabletDevice>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Geldbeträge als ganze Cent-Werte speichern (SQLite kennt kein echtes decimal).
        var cents = new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<decimal, long>(
            v => (long)Math.Round(v * 100m, MidpointRounding.AwayFromZero), v => v / 100m);
        var centsNullable = new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<decimal?, long?>(
            v => v == null ? null : (long)Math.Round(v.Value * 100m, MidpointRounding.AwayFromZero),
            v => v == null ? null : v.Value / 100m);

        b.Entity<User>(e =>
        {
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.Username).HasMaxLength(64).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(128);
            e.Property(x => x.AvatarFile).HasMaxLength(64);
            e.Property(x => x.CreditLimit).HasConversion(centsNullable);
            e.HasOne<Article>().WithMany().HasForeignKey(x => x.FavoriteArticleId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Category>(e =>
        {
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(64).IsRequired();
        });

        b.Entity<Article>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(128).IsRequired();
            e.Property(x => x.Price).HasConversion(cents);
            e.Property(x => x.SalePrice).HasConversion(centsNullable);
            e.Property(x => x.PurchasePrice).HasConversion(centsNullable);
            e.HasIndex(x => x.SupplierId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Ignore(x => x.IsLowStock);
            e.HasOne(x => x.Category).WithMany(c => c.Articles).HasForeignKey(x => x.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<StockMovement>(e =>
        {
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.UnitCost).HasConversion(centsNullable);
            e.Property(x => x.UnitPrice).HasConversion(centsNullable);
            e.HasOne(x => x.Article).WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Order>(e =>
        {
            e.Property(x => x.Total).HasConversion(cents);
            e.Property(x => x.DiscountTotal).HasConversion(cents);
            e.HasIndex(x => x.CreatedAt);
            e.HasOne(x => x.User).WithMany(u => u.Orders).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.GiftMessage).HasMaxLength(200);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.GiftToUserId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Notification>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(30);
            e.Property(x => x.Text).HasMaxLength(300);
            e.HasIndex(x => new { x.UserId, x.ReadAt });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Activity>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(30);
            e.Property(x => x.Text).HasMaxLength(300);
            e.HasIndex(x => x.CreatedAt);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Article>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<CommunityGoal>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(100);
            e.Property(x => x.Reward).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(100);
            e.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<Poll>(e =>
        {
            e.Property(x => x.Question).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(100);
            e.HasMany(x => x.Options).WithOne().HasForeignKey(x => x.PollId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<PollOption>(e => e.Property(x => x.Text).HasMaxLength(100));
        b.Entity<PollVote>(e =>
        {
            e.HasKey(x => new { x.PollId, x.UserId });
            e.HasOne<Poll>().WithMany().HasForeignKey(x => x.PollId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PollOption>().WithMany().HasForeignKey(x => x.OptionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Post>(e =>
        {
            e.Property(x => x.Text).HasMaxLength(280);
            e.HasIndex(x => x.CreatedAt);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Reactions).WithOne().HasForeignKey(x => x.PostId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<PostReaction>(e =>
        {
            e.HasKey(x => new { x.PostId, x.UserId, x.Emoji });
            e.Property(x => x.Emoji).HasMaxLength(8);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<TabletDevice>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.CreatedBy).HasMaxLength(100);
            e.HasIndex(x => x.TokenHash).IsUnique();
        });
        b.Entity<PongResult>(e =>
        {
            e.Ignore(x => x.Won);
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OrderItem>(e =>
        {
            e.Property(x => x.RegularPrice).HasConversion(cents);
            e.Property(x => x.UnitPrice).HasConversion(cents);
            e.Property(x => x.UnitCost).HasConversion(centsNullable);
            e.Ignore(x => x.LineTotal);
            e.Ignore(x => x.LineDiscount);
            e.HasOne<Order>().WithMany(o => o.Items).HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PurchasePriceChange>(e =>
        {
            e.ToTable("PurchasePriceHistory");
            e.Property(x => x.Price).HasConversion(centsNullable);
            e.HasIndex(x => new { x.ArticleId, x.ValidFrom });
            e.HasOne<Article>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SupplierRequest>(e =>
        {
            e.Property(x => x.SuggestedPrice).HasConversion(centsNullable);
            e.Property(x => x.PurchasePrice).HasConversion(centsNullable);
            e.Property(x => x.Name).HasMaxLength(128);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.DecisionNote).HasMaxLength(500);
            e.HasIndex(x => new { x.SupplierId, x.Status });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Article>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<SupplierPayable>(e =>
        {
            e.Property(x => x.UnitCost).HasConversion(cents);
            e.Property(x => x.Amount).HasConversion(cents);
            e.Property(x => x.Description).HasMaxLength(200);
            e.HasIndex(x => new { x.SupplierId, x.IsPaid });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<StockBatch>(e =>
        {
            e.Property(x => x.UnitCost).HasConversion(centsNullable);
            e.Property(x => x.Note).HasMaxLength(200);
            e.HasIndex(x => new { x.ArticleId, x.Remaining });
            e.HasOne<Article>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Wish>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Note).HasMaxLength(300);
            e.Property(x => x.DoneBy).HasMaxLength(100);
            e.HasIndex(x => new { x.IsDone, x.CreatedAt });
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Likes).WithOne().HasForeignKey(x => x.WishId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<WishLike>(e =>
        {
            e.HasKey(x => new { x.WishId, x.UserId });
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Rating>(e =>
        {
            e.Property(x => x.Comment).HasMaxLength(300);
            e.HasIndex(x => new { x.ArticleId, x.UserId }).IsUnique();
            e.HasOne<Article>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Favorite>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.ArticleId }).IsUnique();
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Article>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Payment>(e =>
        {
            e.Property(x => x.Amount).HasConversion(cents);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.CreatedAt);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<PaymentAllocation>(e =>
        {
            e.Property(x => x.Amount).HasConversion(cents);
            e.HasIndex(x => x.PaymentId);
            e.HasIndex(x => x.OrderId);
            e.HasIndex(x => x.AdjustmentId);
            e.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DebtAdjustment>().WithMany().HasForeignKey(x => x.AdjustmentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<DebtAdjustment>(e =>
        {
            e.Property(x => x.Amount).HasConversion(cents);
            e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
            e.HasIndex(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AuditEntry>(e =>
        {
            e.Property(x => x.Amount).HasConversion(centsNullable);
            e.HasIndex(x => x.Timestamp);
        });
    }

    /// <summary>Das Audit-Log ist append-only: Änderungen und Löschungen werden hart abgelehnt.</summary>
    private void GuardAuditLog()
    {
        foreach (var entry in ChangeTracker.Entries<AuditEntry>())
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Das Vorgangsprotokoll darf nicht verändert oder gelöscht werden.");
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardAuditLog();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        GuardAuditLog();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }
}
