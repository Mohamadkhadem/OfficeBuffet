namespace OfficeBuffet.Endpoints;

public record LoginRequest(string Username, string Password);
public record EmployeeLoginRequest(string NationalCode);
public record ChangePasswordRequest(string Current, string New);
public record UserRequest(string Username, string Password, string? Role = null);
public record UserRoleRequest(string? Role);
public record CurrencyRequest(string? Currency);
public record ItemRequest(string Name, int? CategoryId, long Price, bool IsActive = true);
public record PersonRequest(string Name, string? NationalCode, bool IsActive = true, int? GroupId = null, long? DebtLimit = null);
/// <param name="StartTime">"07:00"; leave both times empty for a category that is always open.</param>
public record MenuCategoryRequest(string? Name, string? StartTime, string? EndTime, int? PersonGroupId, int? PaymentCardId = null,
    string? ExpandFrom = null, string? ExpandUntil = null);
public record PersonGroupRequest(string? Name, long DebtLimit = 0);
public record MoveRequest(int Direction);
public record OrderLine(int ItemId, int Quantity);
public record OrderRequest(int PersonId, List<OrderLine> Lines, string? Note, string? Date = null);
public record PaymentRequest(int PersonId, long Amount, string? Note, int? PaymentCardId = null, bool Cash = false);
public record EditRequestLines(List<OrderLine> Lines);
public record DriveStartRequest(string? Until, string? UntilLabel);
public record SettlementRequest(int PersonId, string Until, string UntilLabel, string? Note);
public record VoidRequest(string? Reason);
public record ClaimEditRequest(long Amount, int? CardId, string? Reason);
/// <param name="Force">Save even if the number fails the Luhn check (the admin confirmed it is right).</param>
public record PaymentCardRequest(string? Title, string? Number, bool Force = false);
public record NewPantryRequest(List<OrderLine> Lines, string? Note);
public record PushKeys(string P256dh, string Auth);
public record PushSubscribeRequest(string Endpoint, PushKeys Keys);
public record PushUnsubscribeRequest(string Endpoint);
public record ImportItemRow(int Row, string? Name, string? Price, string? Category);
public record ImportItemsRequest(List<ImportItemRow> Rows, bool Apply);
public record ImportPersonRow(int Row, string? Name, string? NationalCode, string? Group = null);
public record ImportPeopleRequest(List<ImportPersonRow> Rows, bool Apply);

public static class ApiErrors
{
    public static IResult Bad(string message) => Results.BadRequest(new { error = message });
    public static IResult Conflict(string message) => Results.Conflict(new { error = message });
    public static IResult NotFound(string message) => Results.NotFound(new { error = message });
}

public static class SaveExtensions
{
    /// <summary>
    /// SaveChanges that returns false (and saves nothing) when a concurrency-token column was changed by another
    /// request in between, e.g. two clicks on "approve" for the same receipt.
    /// </summary>
    public static async Task<bool> SaveIfUnchanged(this OfficeBuffet.Data.AppDb db)
    {
        try
        {
            await db.SaveChangesAsync();
            return true;
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
