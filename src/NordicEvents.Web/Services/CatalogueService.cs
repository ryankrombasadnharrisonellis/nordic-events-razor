using Microsoft.EntityFrameworkCore;
using NordicEvents.Web.Data;
using NordicEvents.Web.Records;
using NordicEvents.Web.Security;

namespace NordicEvents.Web.Services;

// Adding to and changing the catalogue (Node: POST / PATCH / DELETE /catalogue in server/routes/materials.js).
// Stock counts and storage moves are logged as stock movements; a recount that would leave a coming event short is refused.
public static class CatalogueService
{
    public static async Task<string> ChangeStockAsync(AppDb db, CurrentUser me, string id, int? stockOnHand, string? storedAt, string? note)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var item = await db.CatalogueItems.FirstOrDefaultAsync(c => c.Id == id) ?? throw new KeyNotFoundException();
        var said = new List<string>();
        await MaterialBookings.ProtectAsync(db, me, stockOnHand < item.StockOnHand ? [item.Id] : [], null, false, async () =>
        {
            if (stockOnHand is { } n)
            {
                if (n < 0) throw new UserError("Stock must be a whole number of 0 or more");
                if (n != item.StockOnHand)
                {
                    db.StockMovements.Add(new StockMovement { CatalogueItemId = item.Id, Type = StockMovementType.Adjust, Quantity = n - item.StockOnHand, UserId = me.Id,
                        Note = $"Stock count: {item.StockOnHand} → {n}{(string.IsNullOrWhiteSpace(note) ? "" : $" ({note.Trim()})")}" });
                    item.StockOnHand = n;
                    said.Add($"Stock counted: {n}");
                }
            }
            if (storedAt is not null)
            {
                var where = storedAt.Trim() is { Length: > 0 } w ? w[..Math.Min(w.Length, 300)] : null;
                if (where != item.StoredAt)
                {
                    db.StockMovements.Add(new StockMovement { CatalogueItemId = item.Id, Type = StockMovementType.Moved, Quantity = item.StockOnHand, UserId = me.Id,
                        Note = $"Now stored at {where ?? "-"} (was {item.StoredAt ?? "-"})" });
                    item.StoredAt = where;
                    said.Add($"Now stored at {where ?? "-"}");
                }
            }
            await db.SaveChangesAsync();
        }, futureOnly: true);
        await tx.CommitAsync();
        return said.Count > 0 ? string.Join(" · ", said) + "." : "Nothing to change.";
    }
}
