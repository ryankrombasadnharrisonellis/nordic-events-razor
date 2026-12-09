using System.Text;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;

namespace NordicEvents.Web.Data;

// The database is the shared schema made by the Node app (prisma/schema.prisma in nordic-events): EF Core
// maps onto it and never changes it (no migrations here). Tables are named after the model ("Event", "Task"),
// columns are camelCase, enums are Postgres enum types, times are "timestamp(3)" holding UTC.
public class AppDb(DbContextOptions<AppDb> options, IHttpContextAccessor? request = null) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Venue> Venues => Set<Venue>();
    public DbSet<Event> Events => Set<Event>();
    public DbSet<EventBrand> EventBrands => Set<EventBrand>();
    public DbSet<EventTask> Tasks => Set<EventTask>();
    public DbSet<TaskOwner> TaskOwners => Set<TaskOwner>();
    public DbSet<EventAccess> EventAccess => Set<EventAccess>();
    public DbSet<EventStaff> EventStaff => Set<EventStaff>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Attendee> Attendees => Set<Attendee>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<BudgetLine> BudgetLines => Set<BudgetLine>();
    public DbSet<Hotel> Hotels => Set<Hotel>();
    public DbSet<TravelLeg> TravelLegs => Set<TravelLeg>();
    public DbSet<EventKitItem> Kit => Set<EventKitItem>();
    public DbSet<Exhibitor> Exhibitors => Set<Exhibitor>();
    public DbSet<StockLine> StockLines => Set<StockLine>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Speaker> Speakers => Set<Speaker>();
    public DbSet<SessionSpeaker> SessionSpeakers => Set<SessionSpeaker>();
    public DbSet<ChecklistTemplate> ChecklistTemplates => Set<ChecklistTemplate>();
    public DbSet<ChecklistTemplateItem> ChecklistTemplateItems => Set<ChecklistTemplateItem>();
    public DbSet<CateringOrder> Catering => Set<CateringOrder>();
    public DbSet<Comment> Comments => Set<Comment>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<EventGuide> EventGuides => Set<EventGuide>();
    public DbSet<VenueGuide> VenueGuides => Set<VenueGuide>();
    public DbSet<OfferSheet> OfferSheets => Set<OfferSheet>();
    public DbSet<DocumentFile> DocumentFiles => Set<DocumentFile>();
    public DbSet<EventOffer> Offers => Set<EventOffer>();
    public DbSet<EventOrder> Orders => Set<EventOrder>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<EventReport> Reports => Set<EventReport>();
    public DbSet<CatalogueItem> CatalogueItems => Set<CatalogueItem>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<AssetMovement> AssetMovements => Set<AssetMovement>();
    public DbSet<BoxItem> BoxItems => Set<BoxItem>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<DesignJob> DesignJobs => Set<DesignJob>();
    public DbSet<DesignAttachment> DesignAttachments => Set<DesignAttachment>();
    public DbSet<CatalogueList> CatalogueLists => Set<CatalogueList>();
    public DbSet<CatalogueListItem> CatalogueListItems => Set<CatalogueListItem>();

    // One shared translator: EF Core compares options between DbContexts, and a new instance per request
    // would make it build a new internal service provider every time (it refuses after 20)
    private static readonly UpperSnakeNameTranslator Translator = new();

    // Every enum the database knows, with its type name there
    public static void MapEnums(Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.NpgsqlDbContextOptionsBuilder o)
    {
        var t = Translator;
        o.MapEnum<Role>("Role", nameTranslator: t);
        o.MapEnum<EventType>("EventType", nameTranslator: t);
        o.MapEnum<EventStatus>("EventStatus", nameTranslator: t);
        o.MapEnum<EventPhase>("EventPhase", nameTranslator: t);
        o.MapEnum<TaskStatus>("TaskStatus", nameTranslator: t);
        o.MapEnum<Priority>("Priority", nameTranslator: t);
        o.MapEnum<AssetStatus>("AssetStatus", nameTranslator: t);
        o.MapEnum<PersonGroup>("PersonGroup", nameTranslator: t);
        o.MapEnum<AttendanceStatus>("AttendanceStatus", nameTranslator: t);
        o.MapEnum<PaymentStatus>("PaymentStatus", nameTranslator: t);
        o.MapEnum<RegistrationStatus>("RegistrationStatus", nameTranslator: t);
        o.MapEnum<YesNoTbc>("YesNoTbc", nameTranslator: t);
        o.MapEnum<SessionType>("SessionType", nameTranslator: t);
        o.MapEnum<StayType>("StayType", nameTranslator: t);
        o.MapEnum<TravelMode>("TravelMode", nameTranslator: t);
        o.MapEnum<BookingStatus>("BookingStatus", nameTranslator: t);
        o.MapEnum<BudgetCategory>("BudgetCategory", nameTranslator: t);
        o.MapEnum<SpendStatus>("SpendStatus", nameTranslator: t);
        o.MapEnum<KitStatus>("KitStatus", nameTranslator: t);
        o.MapEnum<StockSource>("StockSource", nameTranslator: t);
        o.MapEnum<MealType>("MealType", nameTranslator: t);
        o.MapEnum<OrderStatus>("OrderStatus", nameTranslator: t);
        o.MapEnum<LeadStatus>("LeadStatus", nameTranslator: t);
        o.MapEnum<ShipmentStatus>("ShipmentStatus", nameTranslator: t);
        o.MapEnum<MaterialKind>("MaterialKind", nameTranslator: t);
        o.MapEnum<StockMovementType>("StockMovementType", nameTranslator: t);
        o.MapEnum<CatalogueCategory>("CatalogueCategory", nameTranslator: t);
        o.MapEnum<DesignJobStatus>("DesignJobStatus", nameTranslator: t);
        o.MapEnum<MovementStatus>("MovementStatus", nameTranslator: t);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // Stored without a zone, always UTC: read back as UTC, written as the UTC wall time
        b.Properties<DateTime>().HaveColumnType("timestamp(3) without time zone").HaveConversion<UtcConverter>();
        b.Properties<DateTime?>().HaveColumnType("timestamp(3) without time zone").HaveConversion<NullableUtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<EventTask>().ToTable("Task");
        m.Entity<PriceList>();
        m.Entity<PriceListItem>();
        m.Entity<EventBrand>().HasKey(x => new { x.EventId, x.BrandId });
        m.Entity<TaskOwner>().HasKey(x => new { x.TaskId, x.UserId });
        m.Entity<EventTask>().HasMany(x => x.Owners).WithOne().HasForeignKey(x => x.TaskId);
        m.Entity<Event>().HasMany(x => x.Brands).WithOne().HasForeignKey(x => x.EventId);
        m.Entity<Event>().HasMany(x => x.Tasks).WithOne(x => x.Event).HasForeignKey(x => x.EventId);
        m.Entity<Event>().HasMany(x => x.Attendees).WithOne().HasForeignKey(x => x.EventId);
        m.Entity<Event>().HasMany(x => x.Sessions).WithOne().HasForeignKey(x => x.EventId);
        m.Entity<Event>().HasMany(x => x.Staff).WithOne().HasForeignKey(x => x.EventId);
        m.Entity<Event>().HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId);
        m.Entity<Event>().HasOne(x => x.Venue).WithMany().HasForeignKey(x => x.VenueId);
        m.Entity<SessionSpeaker>().HasKey(x => new { x.SessionId, x.SpeakerId });
        m.Entity<ChecklistTemplate>().HasMany(x => x.Items).WithOne().HasForeignKey(x => x.TemplateId);
        m.Entity<EventAccess>().Property(x => x.Areas).HasColumnType("jsonb");
        m.Entity<Attendee>().Property(x => x.Days).HasColumnType("jsonb");
        // Made by the database (random, opaque): left out of inserts
        m.Entity<Attendee>().Property(x => x.BadgeCode).HasDefaultValueSql("upper(substr(replace((gen_random_uuid())::text, '-'::text, ''::text), 1, 12))");
        m.Entity<EventAccess>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
        m.Entity<EventStaff>().Property(x => x.Days).HasColumnType("jsonb");
        m.Entity<EventStaff>().Property(x => x.Nights).HasColumnType("jsonb");
        m.Entity<Event>().Property(x => x.FxRates).HasColumnType("jsonb");
        m.Entity<EventOrder>().Property(x => x.Lines).HasColumnType("jsonb");
        m.Entity<Event>().HasOne(x => x.Report).WithOne().HasForeignKey<EventReport>(r => r.EventId);
        m.Entity<Shipment>().HasMany(x => x.Parcels).WithOne(x => x.Shipment).HasForeignKey(x => x.ShipmentId);
        m.Entity<Shipment>().HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById);
        m.Entity<Asset>().HasMany(x => x.Movements).WithOne(x => x.Asset).HasForeignKey(x => x.AssetId);
        m.Entity<AssetMovement>().Property(x => x.Destination).HasColumnType("jsonb");
        m.Entity<CatalogueItem>().HasOne(x => x.MadeForEvent).WithMany().HasForeignKey(x => x.MadeForEventId);
        m.Entity<CatalogueList>().HasMany(x => x.Items).WithOne().HasForeignKey(x => x.ListId);
        m.Entity<CatalogueList>().HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById);
        m.Entity<DocumentFile>().HasKey(x => x.DocumentId);
        m.Entity<DocumentFile>().HasOne<Document>().WithOne().HasForeignKey<DocumentFile>(x => x.DocumentId);
        m.Entity<EventGuide>().ToTable("EventGuide", "event_guides");
        m.Entity<VenueGuide>().ToTable("VenueGuide", "event_guides").HasKey(x => x.VenueId);
        m.Entity<VenueGuide>().Property(x => x.Content).HasColumnType("jsonb");
        m.Entity<OfferSheet>().ToTable("OfferSheet", "offer_sheets");
        m.Entity<BoxItem>().ToTable("BoxItem", "box_contents");
        m.Entity<Asset>().HasMany(x => x.Items).WithOne(x => x.Asset).HasForeignKey(x => x.AssetId);
        m.Entity<OfferSheet>().Property(x => x.Content).HasColumnType("jsonb");
        m.Entity<EventGuide>().Property(x => x.Content).HasColumnType("jsonb");
        m.Entity<DesignJob>().HasMany(x => x.Attachments).WithOne().HasForeignKey(x => x.JobId);
        m.Entity<DesignJob>().HasOne(x => x.RequestedBy).WithMany().HasForeignKey(x => x.RequestedById);

        foreach (var entity in m.Model.GetEntityTypes())
        {
            entity.SetTableName(entity.ClrType == typeof(EventTask) ? "Task" : entity.ClrType.Name);
            foreach (var p in entity.GetProperties()) p.SetColumnName(Camel(p.Name));
        }
    }

    public override Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        // @updatedAt is kept by the application in the shared schema
        foreach (var e in ChangeTracker.Entries().Where(e => e.State is EntityState.Modified or EntityState.Added))
            if (e.Metadata.FindProperty("UpdatedAt") is not null) e.Property("UpdatedAt").CurrentValue = DateTime.UtcNow;
        AddActivityForUnloggedChanges();
        NoteAdminLoggedInAs();
        return base.SaveChangesAsync(ct);
    }

    // An admin logged in as someone else: what they change is saved as that person, so the log says who really did it
    private void NoteAdminLoggedInAs()
    {
        var user = request?.HttpContext?.User;
        var admin = user?.FindFirstValue(NordicEvents.Web.Security.ExampleAccounts.SwitchedFromNameClaim);
        var actor = user?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(admin) || string.IsNullOrEmpty(actor)) return;
        var note = $" · done by {admin} while logged in as {user!.FindFirstValue(ClaimTypes.Name)}";
        foreach (var e in ChangeTracker.Entries<Activity>().Where(e => e.State == EntityState.Added && e.Entity.UserId == actor && !e.Entity.Summary.EndsWith(note)))
            e.Entity.Summary += note;
    }

    // Existing workflow entries describe the operation as a whole. For ordinary saves without one,
    // record the affected records and field names, without copying sensitive values into the log.
    private void AddActivityForUnloggedChanges()
    {
        var user = request?.HttpContext?.User;
        var actor = user?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (user?.Identity?.IsAuthenticated != true || string.IsNullOrEmpty(actor)) return;
        if (ChangeTracker.Entries<Activity>().Any(e => e.State == EntityState.Added)) return;
        var changes = ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        foreach (var e in changes)
        {
            if (e.Entity is Activity) continue;
            var fields = e.State == EntityState.Modified
                ? e.Properties.Where(p => p.IsModified && p.Metadata.Name is not ("UpdatedAt" or "SortOrder")).Select(p => ActivityNames.Label(p.Metadata.Name)).ToList()
                : [];
            if (e.State == EntityState.Modified && fields.Count == 0) continue;
            string? Value(string name) => e.Metadata.FindProperty(name) is null ? null : e.Property(name).CurrentValue as string;
            var entity = e.Metadata.ClrType.Name;
            var action = e.State switch { EntityState.Added => "created", EntityState.Deleted => "deleted", _ => "updated" };
            var title = Value("Name") ?? Value("Title") ?? Value("Sku");
            var suffix = string.IsNullOrWhiteSpace(title) ? "" : $" · {title}";
            Activities.Add(new Activity
            {
                UserId = actor, EventId = e.State == EntityState.Deleted && e.Entity is Event ? null : Value("EventId"),
                Action = action, Entity = entity, EntityId = Value("Id") ?? Value("TaskId"),
                Summary = $"{ActivityNames.Label(action)} {ActivityNames.Label(entity).ToLowerInvariant()}{suffix}" +
                    (fields.Count == 0 ? "" : $" · {string.Join(", ", fields)}")
            });
        }
    }

    private static string Camel(string s) => char.ToLowerInvariant(s[0]) + s[1..];

    private class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => DateTime.SpecifyKind(v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v, DateTimeKind.Unspecified),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? DateTime.SpecifyKind(v.Value.Kind == DateTimeKind.Local ? v.Value.ToUniversalTime() : v.Value, DateTimeKind.Unspecified) : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}

// PostEvent ↔ POST_EVENT, EventStatus stays EventStatus
public class UpperSnakeNameTranslator : INpgsqlNameTranslator
{
    public string TranslateTypeName(string clrName) => clrName;
    public string TranslateMemberName(string clrName)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < clrName.Length; i++)
        {
            if (i > 0 && char.IsUpper(clrName[i])) sb.Append('_');
            sb.Append(char.ToUpperInvariant(clrName[i]));
        }
        return sb.ToString();
    }
}
