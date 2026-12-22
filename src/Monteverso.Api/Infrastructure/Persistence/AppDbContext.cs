using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Games;
using Monteverso.Platform.Lobby;
using Monteverso.Platform.Matches;
using Monteverso.Platform.Ratings;

namespace Monteverso.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<LobbyTicket> Tickets => Set<LobbyTicket>();
    public DbSet<LobbyRoom> Rooms => Set<LobbyRoom>();
    public DbSet<RoomMember> RoomMembers => Set<RoomMember>();
    public DbSet<Match> Matches => Set<Match>();
    public DbSet<MatchSeat> MatchSeats => Set<MatchSeat>();
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<PlayerRating> Ratings => Set<PlayerRating>();
    public DbSet<RatingCenter> RatingCenters => Set<RatingCenter>();
    public DbSet<AccountChallenge> AccountChallenges => Set<AccountChallenge>();
    public DbSet<FavoriteGame> FavoriteGames => Set<FavoriteGame>();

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
        player.Property(u => u.ProfileBackgroundColor).HasMaxLength(7);
        player.HasIndex(u => u.DisplayName).IsUnique();

        var favorite = builder.Entity<FavoriteGame>();
        favorite.HasKey(f => new { f.UserId, f.Game });
        favorite.HasOne<AppUser>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
        favorite.Property(f => f.Game).HasMaxLength(32);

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
        ticket.Property(t => t.Game).HasMaxLength(32);
        ticket.Property(t => t.Mode).HasMaxLength(24);
        ticket.HasIndex(t => new { t.Game, t.Mode, t.QueuedAt });
        ticket.HasIndex(t => t.ExpiresAt);

        var room = builder.Entity<LobbyRoom>();
        room.Property(r => r.Code).HasMaxLength(48);
        room.HasIndex(r => r.Code).IsUnique();
        room.Property(r => r.Game).HasMaxLength(32);
        room.Property(r => r.Mode).HasMaxLength(24);
        room.HasOne<AppUser>().WithMany().HasForeignKey(r => r.HostId).OnDelete(DeleteBehavior.NoAction);
        room.HasIndex(r => new { r.Game, r.Public, r.CreatedAt });
        room.HasIndex(r => r.CheckDeadline).HasFilter("[CheckDeadline] IS NOT NULL");
        room.HasMany(r => r.Members).WithOne().HasForeignKey(m => m.RoomId).OnDelete(DeleteBehavior.Cascade);

        var member = builder.Entity<RoomMember>();
        member.HasKey(m => m.UserId);
        member.HasOne<AppUser>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.NoAction);
        member.HasIndex(m => m.ExpiresAt);

        var match = builder.Entity<Match>();
        match.Property(m => m.Game).HasMaxLength(32);
        match.Property(m => m.Mode).HasMaxLength(24);
        match.Property(m => m.Category).HasMaxLength(24);
        match.Property(m => m.Reason).HasMaxLength(100);
        match.Property(m => m.Version).IsConcurrencyToken();
        match.HasIndex(m => m.Deadline).HasFilter("[Deadline] IS NOT NULL");
        match.HasIndex(m => new { m.Game, m.Category, m.Deadline });
        match.HasMany(m => m.Seats).WithOne().HasForeignKey(s => s.MatchId).OnDelete(DeleteBehavior.Cascade);

        var seat = builder.Entity<MatchSeat>();
        seat.HasKey(s => new { s.MatchId, s.Seat });
        seat.HasOne<AppUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.NoAction);
        seat.HasIndex(s => new { s.UserId, s.LeftAt });
        seat.Property(s => s.Outcome).HasConversion<string>().HasMaxLength(8);
    }
}
