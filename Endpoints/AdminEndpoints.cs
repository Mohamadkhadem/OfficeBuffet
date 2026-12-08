using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OfficeBuffet.Data;
using OfficeBuffet.Services;

namespace OfficeBuffet.Endpoints;

/// <summary>Everything the responsible person (admin) can do. All routes require login.</summary>
public static class AdminEndpoints
{
    private const int MaxQuantity = 50;
    private const int MaxOrderLines = 30;
    /// <summary>Upper bound for a price or a single payment (one billion toman); keeps every sum far from overflowing.</summary>
    public const long MaxAmount = 1_000_000_000;
    private const int AuditPageSize = 200;
    private const int MaxBackdateDays = 60;
    private const int MaxNoteLength = 200;

    public static void MapAdmin(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin").RequireAuthorization(Roles.Admin);

        // An item's photo, for anyone signed in (the menu). The address carries the file's name, so it never changes
        // under that address and the browser may keep it.
        app.MapGet("/api/items/{id:int}/image", async (int id, HttpContext ctx, AppDb db, ItemImageStore store) =>
        {
            var item = await db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
            if (item?.ImageFile == null) return ApiErrors.NotFound("عکسی برای این کالا نیست.");
            var path = store.FullPath(item.ImageFile);
            if (!File.Exists(path)) return ApiErrors.NotFound("فایل عکس پیدا نشد.");
            ctx.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; sandbox";
            return Results.File(path, item.ImageContentType ?? "image/jpeg");
        }).RequireAuthorization();

        MapItems(g);
        MapPeople(g);
        MapOrders(g);
        MapPayments(g);
        MapSettlements(g);
        MapUsers(g);
        MapCards(g);

        // The money unit everyone sees (supervisor only). Stored amounts are toman either way.
        g.MapPut("/settings/currency", async (CurrencyRequest req, HttpContext ctx, AppDb db) =>
        {
            if (req.Currency is not (Currency.Toman or Currency.Rial)) return ApiErrors.Bad("واحد پول نامعتبر است.");
            var setting = await db.Settings.FindAsync(Currency.SettingKey);
            var old = setting?.Value == Currency.Rial ? Currency.Rial : Currency.Toman;
            if (old == req.Currency) return Results.Ok();
            if (setting == null) db.Settings.Add(new AppSetting { Key = Currency.SettingKey, Value = req.Currency });
            else setting.Value = req.Currency;
            Audit.Add(db, ctx, "settings.currency", $"{Currency.UnitName(old == Currency.Rial)} ← {Currency.UnitName(req.Currency == Currency.Rial)}");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Supervisor);

        // The security log (read-only; nothing can change or delete it). Newest first; "before" pages back.
        g.MapGet("/audit", async (long? before, AppDb db) =>
            await db.AuditLog.Where(a => before == null || a.Id < before).OrderByDescending(a => a.Id).Take(AuditPageSize)
                .Select(a => new { a.Id, a.At, a.Actor, a.Action, a.Details, a.Ip }).ToListAsync())
            .RequireAuthorization(Roles.Supervisor);
    }

    private static void MapCards(RouteGroupBuilder g)
    {
        // Configuration: pantry supervisor only.
        var sup = g.MapGroup("").RequireAuthorization(Roles.Supervisor);
        g.MapGet("/cards", async (AppDb db) => await db.PaymentCards.OrderBy(c => c.Id).ToListAsync());

        // Card changes decide where everyone's money goes, so each one is in the security log.
        sup.MapPost("/cards", async (PaymentCardRequest req, HttpContext ctx, AppDb db) =>
        {
            var (card, error) = await ValidateCard(req, null, db);
            if (error != null) return error == CheckDigitFailed ? CheckDigitResult() : ApiErrors.Bad(error);
            db.PaymentCards.Add(card!);
            Audit.Add(db, ctx, "card.create", $"«{card!.Title}» {Audit.MaskCard(card.Number)}");
            await db.SaveChangesAsync();
            return Results.Ok(card);
        });

        sup.MapPut("/cards/{id:int}", async (int id, PaymentCardRequest req, HttpContext ctx, AppDb db) =>
        {
            var card = await db.PaymentCards.FindAsync(id);
            if (card == null) return ApiErrors.NotFound("کارت پیدا نشد.");
            var (valid, error) = await ValidateCard(req, id, db);
            if (error != null) return error == CheckDigitFailed ? CheckDigitResult() : ApiErrors.Bad(error);
            if (card.Title != valid!.Title || card.Number != valid.Number)
                Audit.Add(db, ctx, "card.update", $"«{card.Title}» {Audit.MaskCard(card.Number)} ← «{valid.Title}» {Audit.MaskCard(valid.Number)}");
            card.Title = valid.Title;
            card.Number = valid.Number;
            await db.SaveChangesAsync();
            return Results.Ok(card);
        });

        sup.MapDelete("/cards/{id:int}", async (int id, HttpContext ctx, AppDb db) =>
        {
            var card = await db.PaymentCards.FindAsync(id);
            if (card == null) return ApiErrors.NotFound("کارت پیدا نشد.");
            Audit.Add(db, ctx, "card.delete", $"«{card.Title}» {Audit.MaskCard(card.Number)}");
            db.PaymentCards.Remove(card);
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    private static async Task<(PaymentCard? Card, string? Error)> ValidateCard(PaymentCardRequest req, int? id, AppDb db)
    {
        var title = (req.Title ?? "").Trim();
        if (title.Length == 0) return (null, "عنوان کارت را وارد کنید (مثلاً «کارت صبحانه»).");
        if (title.Length > 60) return (null, "عنوان کارت حداکثر ۶۰ حرف است.");
        var number = NationalCode.Normalize(req.Number); // keeps only the digits, Persian or Latin
        if (number.Length != 16) return (null, "شماره کارت باید ۱۶ رقم باشد.");
        if (await db.PaymentCards.AnyAsync(c => c.Number == number && c.Id != id)) return (null, "این شماره کارت قبلاً ثبت شده است.");
        if (!req.Force && !IsValidCardNumber(number)) return (null, CheckDigitFailed);
        return (new PaymentCard { Title = title, Number = number }, null);
    }

    private const string CheckDigitFailed = "شماره کارت با رقم کنترل جور نیست؛ احتمالاً یک رقم اشتباه تایپ شده است.";

    /// <summary>A typo is likely but not certain, so the page asks the admin and can resend with Force.</summary>
    private static IResult CheckDigitResult() =>
        Results.BadRequest(new { error = CheckDigitFailed, confirm = true });

    /// <summary>Luhn check digit, which Iranian bank card numbers follow; catches most typos.</summary>
    private static bool IsValidCardNumber(string digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0;
    }

    private static void MapItems(RouteGroupBuilder g)
    {
        // Configuration: pantry supervisor only.
        var sup = g.MapGroup("").RequireAuthorization(Roles.Supervisor);
        // Items in menu order (category order, then name); uncategorized ("سایر") last.
        g.MapGet("/items", async (AppDb db) =>
        {
            var list = await db.Items.OrderBy(i => i.Category == null).ThenBy(i => i.Category!.SortOrder).ThenBy(i => i.Name)
                .Select(i => new { i.Id, i.Name, i.CategoryId, category = i.Category!.Name, i.Price, i.IsActive, i.ImageFile })
                .ToListAsync();
            return list.Select(i => new { i.Id, i.Name, i.CategoryId, i.category, i.Price, i.IsActive, imageUrl = ItemImageUrl(i.Id, i.ImageFile) });
        });

        // The item's photo (multipart, field "image"); replaces the one it had. The browser has already shrunk it.
        sup.MapPut("/items/{id:int}/image", async (int id, HttpContext ctx, AppDb db, ItemImageStore store) =>
        {
            var item = await db.Items.FindAsync(id);
            if (item == null) return ApiErrors.NotFound("کالا پیدا نشد.");
            if (!ctx.Request.HasFormContentType) return ApiErrors.Bad("عکس کالا را انتخاب کنید.");
            IFormCollection form;
            try { form = await ctx.Request.ReadFormAsync(); }
            catch (Exception e) when (e is InvalidDataException or BadHttpRequestException or IOException)
            {
                return ApiErrors.Bad("حجم عکس حداکثر ۳ مگابایت است.");
            }
            var file = form.Files.GetFile("image");
            if (file == null || file.Length == 0) return ApiErrors.Bad("عکس کالا را انتخاب کنید.");
            if (file.Length > ReceiptStore.MaxBytes) return ApiErrors.Bad("حجم عکس حداکثر ۳ مگابایت است.");
            await using var data = file.OpenReadStream();
            var (bytes, ext, type, error) = await ReceiptStore.Read(data);
            if (error != null) return ApiErrors.Bad(error);
            var saved = await store.Save(bytes!, ext!, type!);
            var old = item.ImageFile;
            item.ImageFile = saved.File;
            item.ImageContentType = saved.ContentType;
            await db.SaveChangesAsync();
            if (old != null) store.Delete(old);
            return Results.Ok(new { imageUrl = ItemImageUrl(item.Id, item.ImageFile) });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(PaymentClaimEndpoints.MaxUploadBytes));

        sup.MapDelete("/items/{id:int}/image", async (int id, AppDb db, ItemImageStore store) =>
        {
            var item = await db.Items.FindAsync(id);
            if (item == null) return ApiErrors.NotFound("کالا پیدا نشد.");
            var old = item.ImageFile;
            item.ImageFile = null;
            item.ImageContentType = null;
            await db.SaveChangesAsync();
            if (old != null) store.Delete(old);
            return Results.Ok();
        });

        sup.MapPost("/items", async (ItemRequest req, AppDb db) =>
        {
            var error = await ValidateItem(req, null, db);
            if (error != null) return ApiErrors.Bad(error);
            var item = new Item { Name = req.Name.Trim(), CategoryId = req.CategoryId, Price = req.Price, IsActive = req.IsActive };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            return Results.Ok(new { item.Id });
        });

        sup.MapPut("/items/{id:int}", async (int id, ItemRequest req, HttpContext ctx, AppDb db) =>
        {
            var item = await db.Items.FindAsync(id);
            if (item == null) return ApiErrors.NotFound("کالا پیدا نشد.");
            var error = await ValidateItem(req, id, db);
            if (error != null) return ApiErrors.Bad(error);
            if (item.Price != req.Price) Audit.Add(db, ctx, "item.price", $"«{item.Name}»: {Currency.Format(item.Price, false)} ← {Currency.Format(req.Price, false)}");
            item.Name = req.Name.Trim();
            item.CategoryId = req.CategoryId;
            item.Price = req.Price;
            item.IsActive = req.IsActive;
            await db.SaveChangesAsync();
            return Results.Ok(new { item.Id });
        });

        sup.MapDelete("/items/{id:int}", async (int id, AppDb db, ItemImageStore store) =>
        {
            var item = await db.Items.FindAsync(id);
            if (item == null) return ApiErrors.NotFound("کالا پیدا نشد.");
            if (await db.Orders.AnyAsync(o => o.ItemId == id))
                return ApiErrors.Conflict("این کالا در سفارش‌ها استفاده شده و قابل حذف نیست؛ به‌جای حذف، غیرفعالش کنید.");
            db.Items.Remove(item);
            await db.SaveChangesAsync();
            if (item.ImageFile != null) store.Delete(item.ImageFile);
            return Results.Ok();
        });
    }

    /// <summary>
    /// Address of an item's photo, or null. The file name is in it (a new photo gets a new random name), so the
    /// browser may keep a photo for good and still sees a replacement at once.
    /// </summary>
    public static string? ItemImageUrl(int id, string? file) =>
        file == null ? null : $"/api/items/{id}/image?v={Path.GetFileNameWithoutExtension(file)[..12]}";

    private static async Task<string?> ValidateItem(ItemRequest req, int? id, AppDb db)
    {
        var name = (req.Name ?? "").Trim();
        if (name.Length == 0) return "نام کالا را وارد کنید.";
        if (req.Price < 0) return "قیمت نمی‌تواند منفی باشد.";
        if (req.Price > MaxAmount) return "قیمت بیش از حد بزرگ است.";
        if (name.Length > 80) return "نام کالا حداکثر ۸۰ حرف است.";
        if (await db.Items.AnyAsync(i => i.Name == name && i.Id != id)) return "کالایی با این نام وجود دارد.";
        if (req.CategoryId is { } categoryId && !await db.MenuCategories.AnyAsync(c => c.Id == categoryId))
            return "دسته‌ی انتخاب‌شده وجود ندارد.";
        return null;
    }

    private static void MapPeople(RouteGroupBuilder g)
    {
        // Configuration: pantry supervisor only.
        var sup = g.MapGroup("").RequireAuthorization(Roles.Supervisor);
        g.MapGet("/people", async (AppDb db) => await db.People.OrderBy(p => p.Name).ToListAsync());

        sup.MapPost("/people", async (PersonRequest req, HttpContext ctx, AppDb db) =>
        {
            var error = await ValidatePerson(req, null, db);
            if (error != null) return ApiErrors.Bad(error);
            var person = new Person { Name = req.Name.Trim(), NationalCode = NormalizedCode(req), IsActive = req.IsActive, GroupId = req.GroupId, DebtLimit = req.DebtLimit };
            if (req.DebtLimit != null) Audit.Add(db, ctx, "person.debt-limit", $"«{person.Name}»: {LimitText(req.DebtLimit)}");
            db.People.Add(person);
            await db.SaveChangesAsync();
            return Results.Ok(person);
        });

        sup.MapPut("/people/{id:int}", async (int id, PersonRequest req, HttpContext ctx, AppDb db) =>
        {
            var person = await db.People.FindAsync(id);
            if (person == null) return ApiErrors.NotFound("شخص پیدا نشد.");
            var error = await ValidatePerson(req, id, db);
            if (error != null) return ApiErrors.Bad(error);
            // The national code is this person's login; changing it (or reactivating) is a security event.
            var code = NormalizedCode(req);
            if (code != person.NationalCode)
                Audit.Add(db, ctx, "person.code", $"«{person.Name}»: {CodeOrDash(person.NationalCode)} ← {CodeOrDash(code)}");
            if (req.IsActive != person.IsActive)
                Audit.Add(db, ctx, req.IsActive ? "person.activate" : "person.deactivate", $"«{person.Name}»");
            if (req.DebtLimit != person.DebtLimit)
                Audit.Add(db, ctx, "person.debt-limit", $"«{person.Name}»: {LimitText(person.DebtLimit)} ← {LimitText(req.DebtLimit)}");
            person.Name = req.Name.Trim();
            person.NationalCode = NormalizedCode(req);
            person.IsActive = req.IsActive;
            person.GroupId = req.GroupId;
            person.DebtLimit = req.DebtLimit;
            await db.SaveChangesAsync();
            return Results.Ok(person);
        });

        sup.MapDelete("/people/{id:int}", async (int id, AppDb db) =>
        {
            var person = await db.People.FindAsync(id);
            if (person == null) return ApiErrors.NotFound("شخص پیدا نشد.");
            if (await db.Orders.AnyAsync(o => o.PersonId == id) || await db.Payments.AnyAsync(p => p.PersonId == id)
                || await db.Settlements.AnyAsync(s => s.PersonId == id) || await db.Requests.AnyAsync(r => r.PersonId == id)
                || await db.PaymentClaims.AnyAsync(c => c.PersonId == id))
                return ApiErrors.Conflict("این شخص سابقه‌ی سفارش یا پرداخت دارد و قابل حذف نیست؛ به‌جای حذف، غیرفعالش کنید.");
            db.People.Remove(person);
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    private static async Task<string?> ValidatePerson(PersonRequest req, int? id, AppDb db)
    {
        var name = (req.Name ?? "").Trim();
        if (name.Length == 0) return "نام شخص را وارد کنید.";
        if (name.Length > 80) return "نام شخص حداکثر ۸۰ حرف است.";
        if (await db.People.AnyAsync(p => p.Name == name && p.Id != id)) return "شخصی با این نام وجود دارد.";
        if (req.GroupId is { } groupId && !await db.PersonGroups.AnyAsync(x => x.Id == groupId))
            return "گروه انتخاب‌شده وجود ندارد.";
        if (req.DebtLimit is < 0 or > 1_000_000_000) return "حد مجاز بدهی نامعتبر است.";
        var code = NormalizedCode(req);
        if (code != null)
        {
            if (!NationalCode.IsValid(code)) return "کد ملی معتبر نیست؛ ۱۰ رقم آن را دوباره بررسی کنید.";
            var owner = await db.People.Where(p => p.NationalCode == code && p.Id != id).Select(p => p.Name).FirstOrDefaultAsync();
            if (owner != null) return $"این کد ملی قبلاً برای «{owner}» ثبت شده است.";
        }
        return null;
    }

    private static string LimitText(long? limit) => limit == null ? "حد گروه" : Currency.Format(limit.Value, false);

    private static string CodeOrDash(string? code) => string.IsNullOrEmpty(code) ? "—" : Audit.MaskCode(code);

    private static string? NormalizedCode(PersonRequest req)
    {
        var code = NationalCode.Normalize(req.NationalCode);
        return code.Length == 0 ? null : code;
    }

    private static void MapOrders(RouteGroupBuilder g)
    {
        g.MapPost("/orders", async (OrderRequest req, HttpContext ctx, AppDb db) =>
        {
            var person = await db.People.FindAsync(req.PersonId);
            if (person == null || !person.IsActive) return ApiErrors.Bad("شخص انتخاب‌شده معتبر نیست.");
            var lines = (req.Lines ?? []).Where(l => l.Quantity > 0)
                .GroupBy(l => l.ItemId).Select(x => new OrderLine(x.Key, x.Sum(l => Math.Min(l.Quantity, MaxQuantity + 1)))).ToList();
            if (lines.Count == 0) return ApiErrors.Bad("حداقل یک قلم انتخاب کنید.");
            if (lines.Count > MaxOrderLines) return ApiErrors.Bad($"حداکثر {MaxOrderLines} قلم در هر ثبت.");
            if (lines.Any(l => l.Quantity > MaxQuantity)) return ApiErrors.Bad($"تعداد هر قلم حداکثر {MaxQuantity} است.");

            var itemIds = lines.Select(l => l.ItemId).Distinct().ToList();
            var items = await db.Items.Include(i => i.Category).Where(i => itemIds.Contains(i.Id) && i.IsActive).ToDictionaryAsync(i => i.Id);
            if (items.Count != itemIds.Count) return ApiErrors.Bad("یکی از اقلام انتخاب‌شده معتبر یا فعال نیست.");
            // The staff group still applies here; opening hours don't, since the manager may record a paper list later.
            var notForPerson = items.Values.FirstOrDefault(i => i.Category != null && !i.Category.IsFor(person.GroupId));
            if (notForPerson != null)
                return ApiErrors.Bad($"«{notForPerson.Name}» از دسته‌ی «{notForPerson.Category!.Name}» است که برای گروه این شخص نیست.");

            var now = DateTime.UtcNow;
            var at = now;
            DateTime? enteredAt = null;
            // An earlier day, for orders written on paper while nobody could use the app.
            if (!string.IsNullOrWhiteSpace(req.Date))
            {
                if (!TryParseUtc(req.Date, out at)) return ApiErrors.Bad("تاریخ نامعتبر است.");
                if (at > now.AddMinutes(5)) return ApiErrors.Bad("ثبت سفارش برای تاریخ آینده ممکن نیست.");
                if (at < now.AddDays(-MaxBackdateDays)) return ApiErrors.Bad($"سفارش را حداکثر تا {MaxBackdateDays} روز قبل می‌توان ثبت کرد.");
                var latest = await LatestSettlement(db, person.Id);
                if (latest != null && latest.Until > at)
                    return ApiErrors.Bad($"حساب این شخص تا {latest.UntilLabel} تسویه شده؛ برای قبل از آن نمی‌توان سفارش ثبت کرد.");
                if (at < now.AddMinutes(-5)) enteredAt = now;
                else at = now;
            }

            var note = Clip(req.Note);
            var by = ctx.User.Identity!.Name!;
            var orders = lines.GroupBy(l => l.ItemId).Select(grp =>
            {
                var item = items[grp.Key];
                var qty = grp.Sum(l => l.Quantity);
                return new Order
                {
                    PersonId = person.Id, ItemId = item.Id, ItemName = item.Name, UnitPrice = item.Price,
                    Quantity = qty, Total = item.Price * qty, Note = note, CreatedAt = at, CreatedBy = by, EnteredAt = enteredAt,
                };
            }).ToList();
            db.Orders.AddRange(orders);
            await db.SaveChangesAsync();
            return Results.Ok(new { count = orders.Count, total = orders.Sum(o => o.Total) });
        });

        g.MapPost("/orders/{id:int}/void", async (int id, VoidRequest req, HttpContext ctx, AppDb db) =>
        {
            var order = await db.Orders.FindAsync(id);
            if (order == null) return ApiErrors.NotFound("سفارش پیدا نشد.");
            if (order.VoidedAt != null) return ApiErrors.Conflict("این سفارش قبلاً ابطال شده است.");
            var reason = Clip(req.Reason);
            if (reason == null) return ApiErrors.Bad("دلیل ابطال را بنویسید.");
            order.VoidedAt = DateTime.UtcNow;
            order.VoidedBy = ctx.User.Identity!.Name;
            order.VoidReason = reason;
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    private static void MapPayments(RouteGroupBuilder g)
    {
        // A bank transfer comes as multipart/form-data with the receipt photo (receipt, personId, amount, cardId, note);
        // only a cash payment may come without one, as JSON with "cash": true.
        g.MapPost("/payments", async (HttpContext ctx, AppDb db, ReceiptStore store) =>
        {
            PaymentRequest? req;
            PaymentClaimEndpoints.ReceiptPhoto? photo = null;
            if (ctx.Request.HasFormContentType)
            {
                var (read, error) = await PaymentClaimEndpoints.ReadReceiptForm(ctx, db);
                if (error != null) return error;
                photo = read!;
                var f = photo.Form;
                req = new PaymentRequest(
                    int.TryParse(f["personId"], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ? pid : 0,
                    long.TryParse(f["amount"], NumberStyles.None, CultureInfo.InvariantCulture, out var a) ? a : 0,
                    f["note"],
                    int.TryParse(f["cardId"], NumberStyles.None, CultureInfo.InvariantCulture, out var cid) ? cid : null);
            }
            else
            {
                try { req = await ctx.Request.ReadFromJsonAsync<PaymentRequest>(); }
                catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { req = null; }
                if (req == null) return ApiErrors.Bad("اطلاعات پرداخت نامعتبر است.");
                if (!req.Cash) return ApiErrors.Bad("عکس فیش واریزی را پیوست کنید؛ فقط پرداخت نقدی بدون فیش ثبت می‌شود.");
            }
            var person = await db.People.FindAsync(req.PersonId);
            if (person == null) return ApiErrors.Bad("شخص انتخاب‌شده معتبر نیست.");
            if (req.Amount <= 0) return ApiErrors.Bad("مبلغ پرداخت باید بیشتر از صفر باشد.");
            if (req.Amount > MaxAmount) return ApiErrors.Bad("مبلغ پرداخت بیش از حد بزرگ است.");
            if (req.PaymentCardId is { } cardId && !await db.PaymentCards.AnyAsync(c => c.Id == cardId))
                return ApiErrors.Bad("کارت انتخاب‌شده وجود ندارد.");
            var payment = new Payment
            {
                PersonId = person.Id, Amount = req.Amount, PaymentCardId = req.PaymentCardId, Note = Clip(req.Note),
                CreatedBy = ctx.User.Identity!.Name!, IsCash = photo == null,
            };
            db.Payments.Add(payment);
            if (photo != null)
            {
                // Kept as an approved receipt tied to the payment, so the photo shows wherever the payment does
                // and the same photo can't be used again.
                var saved = await store.Save(photo.Bytes, photo.Ext, photo.Type);
                db.PaymentClaims.Add(new PaymentClaim
                {
                    PersonId = person.Id, Amount = req.Amount, PaymentCardId = req.PaymentCardId, Note = payment.Note,
                    ReceiptFile = saved.File, ReceiptContentType = saved.ContentType, ReceiptBytes = saved.Bytes, ReceiptSha256 = saved.Sha256,
                    Status = ClaimStatus.Approved, ReviewedAt = payment.CreatedAt, ReviewedBy = payment.CreatedBy, Payment = payment,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { payment.Id });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(PaymentClaimEndpoints.MaxUploadBytes));

        g.MapPost("/payments/{id:int}/void", async (int id, VoidRequest req, HttpContext ctx, AppDb db) =>
        {
            var payment = await db.Payments.FindAsync(id);
            if (payment == null) return ApiErrors.NotFound("پرداخت پیدا نشد.");
            if (payment.VoidedAt != null) return ApiErrors.Conflict("این پرداخت قبلاً ابطال شده است.");
            var reason = Clip(req.Reason);
            if (reason == null) return ApiErrors.Bad("دلیل ابطال را بنویسید.");
            payment.VoidedAt = DateTime.UtcNow;
            payment.VoidedBy = ctx.User.Identity!.Name;
            payment.VoidReason = reason;
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    private static void MapSettlements(RouteGroupBuilder g)
    {
        // How much is open (unsettled) for the person up to the cutoff, so the admin sees what a settlement clears.
        g.MapGet("/settlements/preview", async (int personId, string until, AppDb db) =>
        {
            if (!TryParseUtc(until, out var cutoff)) return ApiErrors.Bad("تاریخ نامعتبر است.");
            var latest = await LatestSettlement(db, personId);
            return Results.Ok(new { openAmount = await OpenAmount(db, personId, cutoff), settledUntil = latest?.UntilLabel });
        });

        g.MapPost("/settlements", async (SettlementRequest req, HttpContext ctx, AppDb db) =>
        {
            var person = await db.People.FindAsync(req.PersonId);
            if (person == null) return ApiErrors.Bad("شخص انتخاب‌شده معتبر نیست.");
            if (!TryParseUtc(req.Until, out var cutoff) || !Regex.IsMatch(req.UntilLabel ?? "", @"^\d{4}/\d{2}/\d{2}$"))
                return ApiErrors.Bad("تاریخ نامعتبر است.");
            if (cutoff > DateTime.UtcNow.AddDays(1)) return ApiErrors.Bad("تسویه برای تاریخ آینده ممکن نیست.");
            var latest = await LatestSettlement(db, person.Id);
            if (latest != null && latest.Until >= cutoff)
                return ApiErrors.Bad($"حساب این شخص قبلاً تا {latest.UntilLabel} تسویه شده است.");

            var settlement = new Settlement
            {
                PersonId = person.Id, Until = cutoff, UntilLabel = req.UntilLabel!,
                ClearedAmount = await OpenAmount(db, person.Id, cutoff),
                Note = Clip(req.Note), CreatedBy = ctx.User.Identity!.Name!,
            };
            db.Settlements.Add(settlement);
            await db.SaveChangesAsync();
            return Results.Ok(new { settlement.Id, settlement.ClearedAmount });
        });

        g.MapPost("/settlements/{id:int}/void", async (int id, VoidRequest req, HttpContext ctx, AppDb db) =>
        {
            var settlement = await db.Settlements.FindAsync(id);
            if (settlement == null) return ApiErrors.NotFound("تسویه پیدا نشد.");
            if (settlement.VoidedAt != null) return ApiErrors.Conflict("این تسویه قبلاً ابطال شده است.");
            var reason = Clip(req.Reason);
            if (reason == null) return ApiErrors.Bad("دلیل ابطال را بنویسید.");
            settlement.VoidedAt = DateTime.UtcNow;
            settlement.VoidedBy = ctx.User.Identity!.Name;
            settlement.VoidReason = reason;
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    private static Task<Settlement?> LatestSettlement(AppDb db, int personId) =>
        db.Settlements.Where(s => s.PersonId == personId && s.VoidedAt == null)
            .OrderByDescending(s => s.Until).FirstOrDefaultAsync();

    private static async Task<long> OpenAmount(AppDb db, int personId, DateTime cutoff)
    {
        var consumed = await db.UnsettledOrders(db.Orders)
            .Where(o => o.PersonId == personId && o.VoidedAt == null && o.CreatedAt < cutoff).SumAsync(o => o.Total);
        var paid = await db.UnsettledPayments(db.Payments)
            .Where(p => p.PersonId == personId && p.VoidedAt == null && p.CreatedAt < cutoff).SumAsync(p => p.Amount);
        return consumed - paid;
    }

    private static bool TryParseUtc(string? value, out DateTime utc)
    {
        var ok = DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d);
        utc = ok ? d.UtcDateTime : default;
        return ok;
    }

    private static void MapUsers(RouteGroupBuilder g)
    {
        // Configuration: pantry supervisor only.
        var sup = g.MapGroup("").RequireAuthorization(Roles.Supervisor);
        sup.MapGet("/users", async (AppDb db) =>
            (await db.AdminUsers.OrderBy(u => u.Role).ThenBy(u => u.Id).ToListAsync())
                .Select(u => new { u.Id, u.Username, u.CreatedAt, role = RoleKey(u.Role) }));

        sup.MapPost("/users", async (UserRequest req, HttpContext ctx, AppDb db) =>
        {
            var error = AuthEndpoints.ValidateCredentials(req.Username, req.Password);
            if (error != null) return ApiErrors.Bad(error);
            if (ParseRole(req.Role) is not { } role) return ApiErrors.Bad("سطح دسترسی نامعتبر است.");
            var username = req.Username.Trim();
            if (await db.AdminUsers.AnyAsync(u => u.Username == username)) return ApiErrors.Bad("این نام کاربری وجود دارد.");
            var user = new AdminUser { Username = username, PasswordHash = Passwords.Hash(req.Password), SecurityStamp = Passwords.NewStamp(), Role = role };
            db.AdminUsers.Add(user);
            Audit.Add(db, ctx, "admin.user_create", $"حساب جدید ({Roles.Name(role)}): {username}");
            await db.SaveChangesAsync();
            return Results.Ok(new { user.Id, user.Username, user.CreatedAt, role = RoleKey(user.Role) });
        });

        // Changing someone's level signs them out everywhere, so their next login carries the new level.
        sup.MapPut("/users/{id:int}/role", async (int id, UserRoleRequest req, HttpContext ctx, AppDb db) =>
        {
            if (ParseRole(req.Role) is not { } role) return ApiErrors.Bad("سطح دسترسی نامعتبر است.");
            var user = await db.AdminUsers.FindAsync(id);
            if (user == null) return ApiErrors.NotFound("کاربر پیدا نشد.");
            if (user.Username == ctx.User.Identity!.Name) return ApiErrors.Bad("نمی‌توانید سطح دسترسی خودتان را عوض کنید.");
            if (user.Role == role) return Results.Ok();
            var old = user.Role;
            user.Role = role;
            user.SecurityStamp = Passwords.NewStamp();
            Audit.Add(db, ctx, "admin.user_role", $"{user.Username}: {Roles.Name(old)} ← {Roles.Name(role)}");
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        sup.MapDelete("/users/{id:int}", async (int id, HttpContext ctx, AppDb db) =>
        {
            var user = await db.AdminUsers.FindAsync(id);
            if (user == null) return ApiErrors.NotFound("کاربر پیدا نشد.");
            if (user.Username == ctx.User.Identity!.Name) return ApiErrors.Bad("نمی‌توانید حساب خودتان را حذف کنید.");
            Audit.Add(db, ctx, "admin.user_delete", $"حساب حذف شد ({Roles.Name(user.Role)}): {user.Username}");
            db.AdminUsers.Remove(user);
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    private static string RoleKey(StaffRole role) => role == StaffRole.Supervisor ? "supervisor" : "operator";

    private static StaffRole? ParseRole(string? role) => role switch
    {
        null or "" or "supervisor" => StaffRole.Supervisor,
        "operator" => StaffRole.Operator,
        _ => null,
    };

    private static string? Clip(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length > MaxNoteLength ? text[..MaxNoteLength] : text;
    }
}
