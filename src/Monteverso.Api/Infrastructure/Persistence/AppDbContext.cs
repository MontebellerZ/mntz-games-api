using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Lobby;
using Monteverso.Platform.Matches;
using Monteverso.Platform.Ratings;

namespace Monteverso.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<LobbyTicket> Tickets => Set<LobbyTicket>();
    public DbSet<Match> Matches => Set<Match>();
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<PlayerRating> Ratings => Set<PlayerRating>();
    public DbSet<RatingCenter> RatingCenters => Set<RatingCenter>();
    public DbSet<AccountChallenge> AccountChallenges => Set<AccountChallenge>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        var challenge = builder.Entity<AccountChallenge>();
        challenge.HasKey(c => new { c.UserId, c.Purpose });
        challenge.HasOne<AppUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        challenge.Property(c => c.Purpose).HasConversion<string>().HasMaxLength(16);
        challenge.Property(c => c.Secret).HasMaxLength(1024);
        challenge.Property(c => c.LinkHash).HasMaxLength(32);
        challenge.Property(c => c.Target).HasMaxLength(254);
        challenge.HasIndex(c => c.LinkHash).IsUnique().HasFilter("[LinkHash] IS NOT NULL");

        var player = builder.Entity<AppUser>();
        // Case-insensitive, so "Ana" and "ana" can never coexist.
        player.Property(u => u.DisplayName).UseCollation("Latin1_General_100_CI_AS_SC");
        player.HasIndex(u => u.DisplayName).IsUnique();

        var season = builder.Entity<Season>();
        season.Property(s => s.Id).ValueGeneratedNever();
        season.HasIndex(s => s.StartsAt).IsUnique();

        var rating = builder.Entity<PlayerRating>();
        rating.HasOne<AppUser>().WithMany().HasForeignKey(r => r.UserId);
        rating.HasOne<Season>().WithMany().HasForeignKey(r => r.SeasonId);
        rating.Property(r => r.Game).HasMaxLength(48);
        rating.Property(r => r.Category).HasMaxLength(24);
        rating.HasIndex(r => new { r.UserId, r.Game, r.Category, r.SeasonId }).IsUnique();
        rating.HasIndex(r => new { r.SeasonId, r.Game, r.Category, r.Tier, r.Points });

        var center = builder.Entity<RatingCenter>();
        center.HasKey(c => new { c.Game, c.Category, c.SeasonId });
        center.HasOne<Season>().WithMany().HasForeignKey(c => c.SeasonId);
        center.Property(c => c.Game).HasMaxLength(48);
        center.Property(c => c.Category).HasMaxLength(24);

        var ticket = builder.Entity<LobbyTicket>();
        ticket.HasKey(t => t.UserId);
        ticket.HasOne<AppUser>().WithMany().HasForeignKey(t => t.UserId);
        ticket.Property(t => t.Rhythm).HasMaxLength(12);
        ticket.Property(t => t.InviteCode).HasMaxLength(48);
        ticket.HasIndex(t => t.InviteCode).IsUnique().HasFilter("[InviteCode] IS NOT NULL");
        ticket.HasIndex(t => new { t.Rhythm, t.CreatedAt });
        ticket.HasIndex(t => t.ExpiresAt);

        var match = builder.Entity<Match>();
        match.HasOne<AppUser>().WithMany().HasForeignKey(m => m.WhiteId).OnDelete(DeleteBehavior.NoAction);
        match.HasOne<AppUser>().WithMany().HasForeignKey(m => m.BlackId).OnDelete(DeleteBehavior.NoAction);
        match.HasIndex(m => new { m.WhiteId, m.FinishedAt });
        match.HasIndex(m => new { m.BlackId, m.FinishedAt });
        match.HasIndex(m => m.Deadline).HasFilter("[Deadline] IS NOT NULL");
        match.Property(m => m.Rhythm).HasMaxLength(12);
        match.Property(m => m.Result).HasMaxLength(8);
        match.Property(m => m.DrawOfferedBy).HasMaxLength(8);
        match.Property(m => m.DrawDeclinedBy).HasMaxLength(8);
        match.Property(m => m.RematchBy).HasMaxLength(8);
        match.Property(m => m.Reason).HasMaxLength(100);
        match.Property(m => m.Version).IsConcurrencyToken();
    }
}
