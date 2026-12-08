using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmartParking.Backend;

var builder = WebApplication.CreateBuilder(args);

// Lắng nghe trên tất cả card mạng (0.0.0.0:5000) để ESP32 và máy tính đều kết nối được
builder.WebHost.UseUrls("http://0.0.0.0:5000");

// Cấu hình CORS cho Frontend
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
    });
});

var app = builder.Build();
app.UseCors();

// Kích hoạt WebSocket 2 chiều chuẩn thời gian thực (Realtime)
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(15)
});

// Phục vụ giao diện Web Frontend trực tiếp trên cổng 5000
string frontendPath = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "frontend"));
if (Directory.Exists(frontendPath))
{
    var fileServerOptions = new FileServerOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(frontendPath),
        RequestPath = "",
        EnableDefaultFiles = true
    };
    fileServerOptions.StaticFileOptions.OnPrepareResponse = ctx =>
    {
        var name = ctx.File.Name;
        if (name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("sw.js", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            ctx.Context.Response.Headers["Pragma"] = "no-cache";
        }
    };
    app.UseFileServer(fileServerOptions);
}

string dbPath = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "database", "smart_parking.json"));

// Danh sách kết nối WebSocket đang hoạt động
List<WebSocket> activeWebSockets = new();
object wsLock = new();

// Trạng thái chờ quẹt thẻ trực tiếp để gán cho người dùng (Chế độ Gán Thẻ Admin)
object enrollLock = new();
string? pendingEnrollUsername = null;
DateTime? pendingEnrollExpiresAt = null;

// Hàm phát tin nhắn thời gian thực tới tất cả Web Client đang mở
async Task BroadcastRealtimeAsync(string eventType, object data)
{
    var message = JsonSerializer.Serialize(new { @event = eventType, data = data, timestamp = DateTime.UtcNow });
    var bytes = Encoding.UTF8.GetBytes(message);
    var buffer = new ArraySegment<byte>(bytes);

    List<WebSocket> socketsToBroadcast;
    lock (wsLock)
    {
        socketsToBroadcast = activeWebSockets.Where(s => s.State == WebSocketState.Open).ToList();
    }

    foreach (var socket in socketsToBroadcast)
    {
        try
        {
            await socket.SendAsync(buffer, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch
        {
            // Socket lỗi hoặc ngắt kết nối
        }
    }

    lock (wsLock)
    {
        activeWebSockets.RemoveAll(s => s.State != WebSocketState.Open);
    }
}

// ---------------- KHỞI TẠO MÁY CHỦ MQTT BROKER EMBEDDED (CỔNG 1883) ----------------
var mqttBroker = new EmbeddedMqttBroker(1883);

bool IsSlotUnallocated(SlotModel s, DatabaseModel db) =>
    !s.Status.Equals("occupied", StringComparison.OrdinalIgnoreCase) &&
    !s.Status.Equals("assigned", StringComparison.OrdinalIgnoreCase) &&
    !db.Sessions.Any(sess => (sess.Status == "active" || sess.Status == "booked") &&
        !string.IsNullOrEmpty(sess.SlotCode) &&
        sess.SlotCode.Equals(s.SlotCode, StringComparison.OrdinalIgnoreCase));

int CountFreeSlots(DatabaseModel db) => db.Slots.Count(s => IsSlotUnallocated(s, db));

async Task PublishParkingStateAsync(DatabaseModel db)
{
    var statePayload = JsonSerializer.Serialize(new
    {
        free_slots = CountFreeSlots(db),
        total_slots = db.Slots.Count
    });
    await mqttBroker.PublishAsync("parking/system/state", statePayload);
}

// Tải CSDL JSON
(int durSec, int totalFee) CalculateSessionFee(string? checkInIso, DateTimeOffset checkOutUtc, TariffModel? tariff)
{
    int durSec = 1;
    if (!string.IsNullOrWhiteSpace(checkInIso) &&
        DateTimeOffset.TryParse(checkInIso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var inTime))
    {
        durSec = Math.Max(1, (int)(checkOutUtc.ToUniversalTime() - inTime.ToUniversalTime()).TotalSeconds);
    }
    int blockSec = (tariff != null && tariff.BlockDurationSec > 0) ? tariff.BlockDurationSec : 60;
    int feePerBlock = (tariff != null && tariff.FeePerBlock > 0) ? tariff.FeePerBlock : 5000;
    int blocks = Math.Max(1, (int)Math.Ceiling((double)durSec / blockSec));
    int totalFee = blocks * feePerBlock;
    return (durSec, totalFee);
}

DatabaseModel LoadDb()
{
    if (File.Exists(dbPath))
    {
        try
        {
            var json = File.ReadAllText(dbPath);
            var model = JsonSerializer.Deserialize<DatabaseModel>(json);
            if (model != null)
            {
                if (model.Users == null) model.Users = new List<UserModel>();
                if (model.Users.Count == 0)
                {
                    model.Users.Add(new UserModel { Username = "admin", Password = "123456", FullName = "Quản trị viên", Role = "admin", Balance = 500000, LicensePlate = "ADMIN-CAR", CardUid = "F4E5D6C7", CreatedAt = DateTime.UtcNow.ToString("o") });
                    model.Users.Add(new UserModel { Username = "loc", Password = "123654", FullName = "Nguyễn Tấn Lộc", Role = "user", Balance = 150000, LicensePlate = "51F-123.45", CardUid = "C3BD3603", CreatedAt = DateTime.UtcNow.ToString("o") });
                    model.Users.Add(new UserModel { Username = "bi", Password = "123456", FullName = "Trần Văn Bi", Role = "user", Balance = 200000, LicensePlate = "43B-999.88", CardUid = "53E72A03", CreatedAt = DateTime.UtcNow.ToString("o") });
                    SaveDb(model);
                }
                bool repairedHistory = false;
                if (model.History != null)
                {
                    foreach (var h in model.History)
                    {
                        if ((h.DurationSec == null || h.DurationSec <= 1) &&
                            !string.IsNullOrWhiteSpace(h.CheckInTime) &&
                            !string.IsNullOrWhiteSpace(h.CheckOutTime) &&
                            DateTimeOffset.TryParse(h.CheckOutTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var outDto))
                        {
                            var (repairedDur, repairedFee) = CalculateSessionFee(h.CheckInTime, outDto, model.Tariff);
                            if (repairedDur > 1 || h.TotalFee != repairedFee)
                            {
                                h.DurationSec = repairedDur;
                                h.TotalFee = repairedFee;
                                repairedHistory = true;
                            }
                        }
                    }
                }
                if (repairedHistory)
                {
                    SaveDb(model);
                }
                return model;
            }
        }
        catch { }
    }

    var defaultDb = new DatabaseModel
    {
        Slots = new List<SlotModel>
        {
            new() { Id = 1, SlotCode = "S1", Status = "free", CurrentDistance = 125, UpdatedAt = DateTime.UtcNow.ToString("o") },
            new() { Id = 2, SlotCode = "S2", Status = "free", CurrentDistance = 115, UpdatedAt = DateTime.UtcNow.ToString("o") },
            new() { Id = 3, SlotCode = "S3", Status = "free", CurrentDistance = 130, UpdatedAt = DateTime.UtcNow.ToString("o") },
            new() { Id = 4, SlotCode = "S4", Status = "free", CurrentDistance = 105, UpdatedAt = DateTime.UtcNow.ToString("o") }
        },
        Sessions = new List<SessionModel>(),
        History = new List<SessionModel>(),
        Cards = new List<CardModel>
        {
            new() { Uid = "C3BD3603", CardType = "standard", LicensePlate = "51F-123.45", OwnerName = "Nguyễn Tấn Lộc" },
            new() { Uid = "53E72A03", CardType = "monthly", LicensePlate = "43B-999.88", OwnerName = "Trần Văn Bi" },
            new() { Uid = "F4E5D6C7", CardType = "vip", LicensePlate = "ADMIN-CAR", OwnerName = "Quản trị viên" }
        },
        Users = new List<UserModel>
        {
            new() { Username = "admin", Password = "123456", FullName = "Quản trị viên", Role = "admin", Balance = 500000, LicensePlate = "ADMIN-CAR", CardUid = "F4E5D6C7", CreatedAt = DateTime.UtcNow.ToString("o") },
            new() { Username = "loc", Password = "123654", FullName = "Nguyễn Tấn Lộc", Role = "user", Balance = 150000, LicensePlate = "51F-123.45", CardUid = "C3BD3603", CreatedAt = DateTime.UtcNow.ToString("o") },
            new() { Username = "bi", Password = "123456", FullName = "Trần Văn Bi", Role = "user", Balance = 200000, LicensePlate = "43B-999.88", CardUid = "53E72A03", CreatedAt = DateTime.UtcNow.ToString("o") }
        },
        Tariff = new TariffModel { BlockDurationSec = 60, FeePerBlock = 5000 }
    };
    SaveDb(defaultDb);
    return defaultDb;
}

void SaveDb(DatabaseModel model)
{
    try
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(dbPath, json);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[DB ERROR] {ex.Message}");
    }
}

// ---------------- HÀM NGHIỆP VỤ XỬ LÝ QUẸT THẺ (DÙNG CHUNG MQTT & REST) ----------------
async Task<object> ProcessScanCardAsync(string rawUid, int gate)
{
    var db = LoadDb();
    string uid = (rawUid ?? "C3BD3603").Trim().ToUpper();

    var card = db.Cards.FirstOrDefault(c => c.Uid.Equals(uid, StringComparison.OrdinalIgnoreCase));
    var user = db.Users.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u.CardUid) && u.CardUid.Equals(uid, StringComparison.OrdinalIgnoreCase));
    var activeSess = db.Sessions.FirstOrDefault(s => s.CardUid.Equals(uid, StringComparison.OrdinalIgnoreCase) && s.Status == "active");

    // Chặn thẻ chưa cấp cho bất kỳ khách hàng nào (không tạo biển số giả, không mở barrier)
    if (user == null && !(gate == 2 && activeSess != null))
    {
        if (card == null)
        {
            db.Cards.Add(new CardModel
            {
                Uid = uid,
                CardType = "standard",
                LicensePlate = "",
                OwnerName = "Chưa cấp thẻ"
            });
            SaveDb(db);
            await BroadcastRealtimeAsync("CARDS_UPDATED", db.Cards);
        }

        Console.WriteLine($"[CHẶN THẺ CHƯA CẤP] Thẻ {uid} (Cổng {gate}) chưa được cấp cho khách hàng nào -> Từ chối mở cổng!");
        var unregRes = new
        {
            status = "error",
            code = 7,
            reason = "unregistered",
            message = $"Thẻ {uid} chưa được cấp cho khách hàng! Vui lòng liên hệ Admin để quẹt gán thẻ trước khi sử dụng.",
            gate = gate,
            uid = uid
        };
        await BroadcastRealtimeAsync("SCAN_EVENT", unregRes);
        await mqttBroker.PublishAsync("parking/rfid/result", JsonSerializer.Serialize(unregRes));
        return unregRes;
    }

    if (card == null)
    {
        card = new CardModel
        {
            Uid = uid,
            CardType = user?.Role == "admin" ? "vip" : "standard",
            LicensePlate = user?.LicensePlate ?? "",
            OwnerName = user?.FullName ?? user?.Username ?? ""
        };
        db.Cards.Add(card);
    }
    else if (user != null)
    {
        card.LicensePlate = user.LicensePlate;
        card.OwnerName = user.FullName;
    }

    var bookedSess = db.Sessions.FirstOrDefault(s =>
        s.Status == "booked" &&
        (s.CardUid.Equals(uid, StringComparison.OrdinalIgnoreCase) ||
         (!string.IsNullOrWhiteSpace(card.LicensePlate) && !string.IsNullOrWhiteSpace(s.LicensePlate) &&
          s.LicensePlate.Equals(card.LicensePlate, StringComparison.OrdinalIgnoreCase))));
    // Ưu tiên cấp các ô đang trống hoàn toàn ("free"), chỉ lấy ô chưa cấp bị vật cản giả khi không còn ô "free" nào khác
    var availableSlots = db.Slots
        .Where(s => IsSlotUnallocated(s, db))
        .OrderBy(s => s.Status.Equals("free", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ThenBy(s => s.Id)
        .ToList();
    int freeSlots = availableSlots.Count;

    if (gate == 1)
    {
        // CỔNG VÀO
        if (activeSess != null)
        {
            var res = new
            {
                status = "error",
                code = 4,
                reason = "duplicate",
                message = $"Thẻ {uid} đã ở trong bãi! Quét ở cổng RA.",
                gate = 1,
                uid = uid
            };
            await BroadcastRealtimeAsync("SCAN_EVENT", res);
            await mqttBroker.PublishAsync("parking/rfid/result", JsonSerializer.Serialize(res));
            return res;
        }

        string assignedSlot;
        if (bookedSess != null)
        {
            // KHÁCH ĐÃ ĐẶT CHỖ TRƯỚC -> Kích hoạt phiên đỗ xe và giữ nguyên ô đã đặt!
            assignedSlot = string.IsNullOrWhiteSpace(bookedSess.SlotCode) ? "S1" : bookedSess.SlotCode;
            var reservedSlot = db.Slots.FirstOrDefault(s => s.SlotCode.Equals(assignedSlot, StringComparison.OrdinalIgnoreCase));
            if (reservedSlot != null)
            {
                reservedSlot.Status = "assigned";
                reservedSlot.Occupant = card.LicensePlate;
                reservedSlot.LicensePlate = card.LicensePlate;
                reservedSlot.IsValidCar = false;
                reservedSlot.Warning = null;
                reservedSlot.UpdatedAt = DateTime.UtcNow.ToString("o");
            }

            bookedSess.CardUid = uid;
            bookedSess.CheckInTime = DateTime.UtcNow.ToString("o"); // Bắt đầu tính tiền từ lúc thực sự qua Cổng Vào
            bookedSess.Status = "active";
            bookedSess.GateIn = 1;
            bookedSess.LicensePlate = card.LicensePlate;
            bookedSess.OwnerName = card.OwnerName;
            SaveDb(db);
            Console.WriteLine($"[MQTT CHECKIN ĐẶT TRƯỚC] Xe {card.LicensePlate} (Thẻ {uid}) đã đến nhận ô đặt trước {assignedSlot}!");
        }
        else
        {
            if (freeSlots <= 0)
            {
                var res = new
                {
                    status = "error",
                    code = 3,
                    reason = "full",
                    message = "Bãi đỗ xe đã đầy! Xin quay lại sau.",
                    gate = 1,
                    uid = uid
                };
                await BroadcastRealtimeAsync("SCAN_EVENT", res);
                await mqttBroker.PublishAsync("parking/rfid/result", JsonSerializer.Serialize(res));
                return res;
            }

            // Tìm ô đỗ trống đầu tiên (chưa cấp cho xe nào) để chỉ định cố định cho xe
            var firstFree = availableSlots.FirstOrDefault();
            assignedSlot = firstFree?.SlotCode ?? "S1";
            if (firstFree != null)
            {
                firstFree.Status = "assigned"; // Gắn cờ chờ xe vào đỗ
                firstFree.Occupant = card.LicensePlate;
                firstFree.LicensePlate = card.LicensePlate;
                firstFree.IsValidCar = false;
                firstFree.Warning = null;
                firstFree.CurrentDistance = 180;
                firstFree.UpdatedAt = DateTime.UtcNow.ToString("o");
            }

            var newSession = new SessionModel
            {
                Id = db.Sessions.Count + db.History.Count + 1,
                SessionCode = Guid.NewGuid().ToString("N"),
                CardUid = uid,
                SlotCode = assignedSlot,
                CheckInTime = DateTime.UtcNow.ToString("o"),
                Status = "active",
                GateIn = 1,
                LicensePlate = card.LicensePlate,
                OwnerName = card.OwnerName
            };

            db.Sessions.Add(newSession);
            SaveDb(db);
        }

        var successRes = new
        {
            status = "success",
            code = 1,
            action = "in",
            message = bookedSess != null
                ? $"Chào mừng xe {card.LicensePlate} (Đã đặt trước)! Mời đỗ ô {assignedSlot}"
                : $"Xe {card.LicensePlate} vào bãi! Mời đỗ ô {assignedSlot}",
            gate = 1,
            uid = uid,
            license_plate = card.LicensePlate,
            owner_name = card.OwnerName,
            slot_code = assignedSlot,
            assigned_slot = assignedSlot,
            free_slots = CountFreeSlots(db),
            check_in_time = DateTime.UtcNow
        };

        await BroadcastRealtimeAsync("SCAN_EVENT", successRes);
        await BroadcastRealtimeAsync("SLOTS_STATE", db.Slots);
        await BroadcastRealtimeAsync("BARRIER_CONTROL", new { gate = 1, command = "auto", timestamp = DateTime.UtcNow });
        await mqttBroker.PublishAsync("parking/rfid/result", JsonSerializer.Serialize(successRes));
        await mqttBroker.PublishAsync("parking/barrier/control", JsonSerializer.Serialize(new { gate = 1, command = "auto" }));
        await PublishParkingStateAsync(db);
        return successRes;
    }
    else
    {
        // CỔNG RA
        if (activeSess == null)
        {
            var res = new
            {
                status = "error",
                code = 5,
                reason = "unknown",
                message = $"Thẻ {uid} chưa vào bãi! Không thể ra.",
                gate = 2,
                uid = uid
            };
            await BroadcastRealtimeAsync("SCAN_EVENT", res);
            await mqttBroker.PublishAsync("parking/rfid/result", JsonSerializer.Serialize(res));
            return res;
        }

        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        var (durSec, totalFee) = CalculateSessionFee(activeSess.CheckInTime, nowUtc, db.Tariff);

        // Kiểm tra số dư ví của User TRƯỚC KHI cho phép ra khỏi bãi
        var userOut = db.Users.FirstOrDefault(u =>
            (!string.IsNullOrEmpty(u.CardUid) && u.CardUid.Equals(uid, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(u.LicensePlate) && !string.IsNullOrEmpty(activeSess.LicensePlate) && u.LicensePlate.Equals(activeSess.LicensePlate, StringComparison.OrdinalIgnoreCase)));

        if (userOut != null && userOut.Balance < totalFee)
        {
            Console.WriteLine($"[CHẶN CỔNG RA - KHÔNG ĐỦ TIỀN] Tài khoản '{userOut.Username}' ({activeSess.LicensePlate}) cần {totalFee:N0} VNĐ nhưng ví chỉ còn {userOut.Balance:N0} VNĐ!");
            var insufficientRes = new
            {
                status = "error",
                code = 6,
                reason = "insufficient_balance",
                message = $"Số dư ví không đủ! Phí gửi xe: {totalFee:N0} VNĐ, ví hiện còn: {userOut.Balance:N0} VNĐ. Vui lòng nhờ Admin nạp thêm tiền!",
                gate = 2,
                uid = uid,
                license_plate = activeSess.LicensePlate,
                owner_name = activeSess.OwnerName,
                duration_sec = durSec,
                total_fee = totalFee,
                balance = userOut.Balance
            };
            await BroadcastRealtimeAsync("SCAN_EVENT", insufficientRes);
            await mqttBroker.PublishAsync("parking/rfid/result", JsonSerializer.Serialize(insufficientRes));
            return insufficientRes;
        }

        activeSess.Status = "completed";
        activeSess.CheckOutTime = nowUtc.UtcDateTime.ToString("o");
        activeSess.DurationSec = durSec;
        activeSess.TotalFee = totalFee;
        activeSess.GateOut = 2;
        Console.WriteLine($"[MQTT CHECKOUT] Xe {activeSess.LicensePlate} ra bãi: Thời gian đỗ = {durSec}s => Phí = {totalFee:N0} VNĐ");

        db.History.Add(activeSess);

        if (!string.IsNullOrEmpty(activeSess.SlotCode))
        {
            var slot = db.Slots.FirstOrDefault(s => s.SlotCode == activeSess.SlotCode);
            if (slot != null)
            {
                slot.Status = "free";
                slot.Occupant = null;
                slot.LicensePlate = null;
                slot.IsValidCar = false;
                slot.Warning = null;
                slot.CurrentDistance = 120;
                slot.UpdatedAt = DateTime.UtcNow.ToString("o");
            }
        }

        db.Sessions.Remove(activeSess);

        // Trừ tiền ví của User nếu có tài khoản (đã đảm bảo đủ số dư ở trên)
        if (userOut != null)
        {
            userOut.Balance -= totalFee;
        }

        SaveDb(db);
        if (userOut != null)
        {
            await BroadcastRealtimeAsync("USER_UPDATE", userOut);
            await BroadcastRealtimeAsync("USERS_UPDATED", db.Users);
        }

        var successOut = new
        {
            status = "success",
            code = 2,
            action = "out",
            message = "Xe ra thành công! Hẹn gặp lại quý khách.",
            gate = 2,
            uid = uid,
            license_plate = activeSess.LicensePlate,
            owner_name = activeSess.OwnerName,
            duration_sec = durSec,
            total_fee = totalFee,
            free_slots = CountFreeSlots(db),
            check_out_time = DateTime.UtcNow
        };

        await BroadcastRealtimeAsync("SCAN_EVENT", successOut);
        await BroadcastRealtimeAsync("SLOTS_STATE", db.Slots);
        await BroadcastRealtimeAsync("BARRIER_CONTROL", new { gate = 2, command = "auto", timestamp = DateTime.UtcNow });
        await mqttBroker.PublishAsync("parking/rfid/result", JsonSerializer.Serialize(successOut));
        await mqttBroker.PublishAsync("parking/barrier/control", JsonSerializer.Serialize(new { gate = 2, command = "auto" }));
        await PublishParkingStateAsync(db);
        return successOut;
    }
}

// ---------------- HÀM CẬP NHẬT CHỖ ĐỖ (XÁC THỰC CHÉO CỔNG VÀO NGHIÊM NGẶT - STRICT GATE-TO-SLOT VALIDATION) ----------------
async Task ProcessSlotUpdateAsync(string slotCode, bool isOccupied, int distanceCm)
{
    var db = LoadDb();
    var slot = db.Slots.FirstOrDefault(s => s.SlotCode.Equals(slotCode, StringComparison.OrdinalIgnoreCase));
    if (slot != null)
    {
        string oldStatus = slot.Status;
        string newStatus = slot.Status;
        string? oldWarning = slot.Warning;

        // XÁC THỰC CHÉO NGHIÊM NGẶT: Chỉ chấp nhận xe đã được hệ thống cấp ĐÚNG mã ô đỗ (slotCode) này!
        // Tuyệt đối không tự ý chuyển đổi sang ô khác chưa được cấp phép.
        var matchingSession = db.Sessions.FirstOrDefault(s => s.Status == "active" &&
            !string.IsNullOrEmpty(s.SlotCode) &&
            s.SlotCode.Equals(slotCode, StringComparison.OrdinalIgnoreCase));
        var bookedForSlot = db.Sessions.FirstOrDefault(s => s.Status == "booked" &&
            !string.IsNullOrEmpty(s.SlotCode) &&
            s.SlotCode.Equals(slotCode, StringComparison.OrdinalIgnoreCase));

        if (isOccupied)
        {
            if (matchingSession != null)
            {
                // [TRƯỜNG HỢP 1]: Ô ĐỖ ĐÃ ĐƯỢC CẤP HỢP LỆ CHO XE ĐÃ QUA CỔNG -> ĐỖ ĐÚNG VỊ TRÍ!
                newStatus = "occupied";
                slot.Occupant = matchingSession.LicensePlate;
                slot.LicensePlate = matchingSession.LicensePlate;
                slot.IsValidCar = true;
                slot.Warning = null;
                if (oldStatus != "occupied")
                {
                    Console.WriteLine($"[XÁC THỰC ĐÚNG Ô] Xe {matchingSession.LicensePlate} đã đỗ đúng vào ô được cấp {slotCode} ({distanceCm} cm)");
                }
            }
            else
            {
                // [TRƯỜNG HỢP 2]: Ô NÀY CHƯA CÓ XE HỢP LỆ QUA CỔNG VÀO!
                newStatus = "obstacle";
                slot.LicensePlate = null;
                slot.IsValidCar = false;

                if (bookedForSlot != null)
                {
                    slot.Occupant = "Chờ xe đặt trước qua cổng";
                    slot.Warning = $"Ô {slotCode} đã đặt trước cho {bookedForSlot.LicensePlate} (Xe chưa quẹt thẻ Cổng Vào)";
                }
                else
                {
                    var unparkedSession = db.Sessions.FirstOrDefault(s => s.Status == "active" &&
                        !string.IsNullOrEmpty(s.SlotCode) &&
                        !db.Slots.Any(sl => sl.Status == "occupied" && sl.SlotCode.Equals(s.SlotCode, StringComparison.OrdinalIgnoreCase)));

                    if (unparkedSession != null)
                    {
                        slot.Occupant = "Đỗ sai ô / Vật cản lạ";
                        slot.Warning = $"Chưa cấp ô {slotCode} (Đã cấp ô {unparkedSession.SlotCode} cho {unparkedSession.LicensePlate})";
                    }
                    else
                    {
                        slot.Occupant = "Vật cản lạ / Người qua";
                        slot.Warning = $"Ô {slotCode} chưa được cấp cho xe nào";
                    }
                }

                if (oldStatus != "obstacle" || oldWarning != slot.Warning)
                {
                    Console.WriteLine($"[CẢNH BÁO VẬT CẢN / SAI Ô] Ô {slotCode} ({distanceCm} cm): {slot.Warning}");
                }
            }
        }
        else
        {
            // HC-SR04 đo được khoảng cách thông thoáng (>= 10cm, không có vật cản)
            var reservedSession = matchingSession ?? bookedForSlot;
            if (reservedSession != null)
            {
                // Ô này vẫn đang được cấp cố định hoặc đặt trước cho 1 xe -> Giữ trạng thái "assigned"
                newStatus = "assigned";
                slot.Occupant = reservedSession.LicensePlate;
                slot.LicensePlate = reservedSession.LicensePlate;
                slot.IsValidCar = false;
                slot.Warning = null;
                if (oldStatus == "occupied")
                {
                    Console.WriteLine($"[XE RỜI VỊ TRÍ ĐỖ] Xe {reservedSession.LicensePlate} đã rời ô {slotCode}, chờ xuất bãi tại Cổng Ra.");
                }
            }
            else
            {
                // Không có phiên gửi xe nào giữ ô này -> Trả về trạng thái TRỐNG hoàn toàn
                newStatus = "free";
                slot.Occupant = null;
                slot.LicensePlate = null;
                slot.IsValidCar = false;
                slot.Warning = null;
                if (oldStatus == "obstacle")
                {
                    Console.WriteLine($"[VẬT CẢN RỜI ĐI] Ô {slotCode} đã thông thoáng ({distanceCm} cm)");
                }
                else if (oldStatus == "occupied")
                {
                    Console.WriteLine($"[XE RỜI Ô] Ô {slotCode} đã trống ({distanceCm} cm)");
                }
            }
        }

        bool statusChanged = (oldStatus != newStatus) || (oldWarning != slot.Warning);
        bool distChanged = Math.Abs(slot.CurrentDistance - distanceCm) >= 2;

        slot.Status = newStatus;
        slot.CurrentDistance = distanceCm;
        slot.UpdatedAt = DateTime.UtcNow.ToString("o");

        if (statusChanged || distChanged)
        {
            SaveDb(db);
            await BroadcastRealtimeAsync("SLOT_UPDATE", new {
                slot_code = slotCode,
                status = slot.Status,
                distance = slot.CurrentDistance,
                occupant = slot.Occupant,
                license_plate = slot.LicensePlate,
                is_valid = slot.IsValidCar,
                warning = slot.Warning
            });
            await BroadcastRealtimeAsync("SLOTS_STATE", db.Slots);
            if (statusChanged)
            {
                await PublishParkingStateAsync(db);
            }
        }
    }
}

// ---------------- LẮNG NGHE & XỬ LÝ SỰ KIỆN MQTT TỪ ESP32 & CLIENTS ----------------
mqttBroker.OnMessageReceived += async (topic, payload) =>
{
    try
    {
        payload = (payload ?? string.Empty).Trim('\0', ' ', '\r', '\n');
        int firstBrace = payload.IndexOf('{');
        if (firstBrace > 0 && payload.IndexOf('}') > firstBrace)
        {
            payload = payload.Substring(firstBrace);
        }
        if (topic.Equals("parking/rfid/scan", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = JsonDocument.Parse(payload);
            string uid = "";
            if (doc.RootElement.TryGetProperty("uid", out var pUid)) uid = pUid.GetString() ?? "";
            int gate = 1;
            if (doc.RootElement.TryGetProperty("gate", out var pGate)) gate = pGate.GetInt32();

            // Kiểm tra xem Admin có đang bật chế độ Quẹt thẻ gán cho khách hàng không
            string? enrollTarget = null;
            lock (enrollLock)
            {
                if (!string.IsNullOrEmpty(pendingEnrollUsername) &&
                    pendingEnrollExpiresAt.HasValue &&
                    DateTime.UtcNow <= pendingEnrollExpiresAt.Value)
                {
                    enrollTarget = pendingEnrollUsername;
                    pendingEnrollUsername = null;
                    pendingEnrollExpiresAt = null;
                }
                else if (pendingEnrollExpiresAt.HasValue && DateTime.UtcNow > pendingEnrollExpiresAt.Value)
                {
                    pendingEnrollUsername = null;
                    pendingEnrollExpiresAt = null;
                }
            }

            if (!string.IsNullOrEmpty(enrollTarget))
            {
                string cleanUid = (uid ?? "").Trim().ToUpper();
                Console.WriteLine($"[MQTT ENROLL] Bắt được thẻ thật UID={cleanUid} (Cổng {gate}) -> Đang gán cho '{enrollTarget}'");
                var db = LoadDb();
                var (ok, msg, updatedUser, updatedCard) = AssignCardToUserInternal(db, enrollTarget, cleanUid, force: false);
                if (ok)
                {
                    await BroadcastRealtimeAsync("CARD_ENROLL_RESULT", new
                    {
                        status = "success",
                        username = enrollTarget,
                        uid = cleanUid,
                        license_plate = updatedUser?.LicensePlate ?? "",
                        full_name = updatedUser?.FullName ?? enrollTarget,
                        message = msg,
                        user = updatedUser
                    });
                    if (updatedUser != null) await BroadcastRealtimeAsync("USER_UPDATE", updatedUser);
                    await BroadcastRealtimeAsync("USERS_UPDATED", db.Users);
                    await BroadcastRealtimeAsync("CARDS_UPDATED", db.Cards);
                }
                else
                {
                    await BroadcastRealtimeAsync("CARD_ENROLL_RESULT", new
                    {
                        status = "error",
                        username = enrollTarget,
                        uid = cleanUid,
                        message = msg
                    });
                }
                // Không mở barrier / không tính lượt xe vào khi đang ở chế độ quẹt gán thẻ
                return;
            }

            Console.WriteLine($"[MQTT SCAN] Nhận tín hiệu quẹt thẻ từ ESP32: UID={uid}, Cổng={gate}");
            await ProcessScanCardAsync(uid, gate);
        }
        else if (topic.StartsWith("parking/slots/", StringComparison.OrdinalIgnoreCase))
        {
            // Ví dụ topic: parking/slots/S1, parking/slots/S2...
            string slotCode = topic.Substring("parking/slots/".Length).Trim().ToUpper();
            using var doc = JsonDocument.Parse(payload);

            bool isOcc = false;
            if (doc.RootElement.TryGetProperty("isOccupied", out var pOcc) || doc.RootElement.TryGetProperty("is_occupied", out pOcc))
            {
                isOcc = pOcc.ValueKind == JsonValueKind.True || (pOcc.ValueKind == JsonValueKind.String && pOcc.GetString()?.ToLower() == "true");
            }

            int dist = -1;
            if (doc.RootElement.TryGetProperty("distanceCm", out var pDist) || doc.RootElement.TryGetProperty("distance_cm", out pDist) || doc.RootElement.TryGetProperty("distance", out pDist))
            {
                dist = pDist.GetInt32();
            }

            await ProcessSlotUpdateAsync(slotCode, isOcc, dist);
        }
        else if (topic.Equals("parking/barrier/control", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = JsonDocument.Parse(payload);
            int gate = 1;
            if (doc.RootElement.TryGetProperty("gate", out var pGate)) gate = pGate.GetInt32();
            string cmd = "auto";
            if (doc.RootElement.TryGetProperty("command", out var pCmd)) cmd = pCmd.GetString() ?? "auto";

            Console.WriteLine($"[MQTT BARRIER CMD] Lệnh từ Client (MQTTX): Cổng {gate} => {cmd}");
            await BroadcastRealtimeAsync("BARRIER_CONTROL", new { gate = gate, command = cmd, timestamp = DateTime.UtcNow });
        }
        else if (topic.Equals("parking/buzzer/control", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = JsonDocument.Parse(payload);
            string st = "off";
            if (doc.RootElement.TryGetProperty("state", out var pSt)) st = pSt.GetString() ?? "off";

            Console.WriteLine($"[MQTT BUZZER CMD] Lệnh từ Client (MQTTX): Còi => {st}");
            await BroadcastRealtimeAsync("BUZZER_CONTROL", new { state = st, timestamp = DateTime.UtcNow });
        }
        else if (topic.Equals("parking/system/sync", StringComparison.OrdinalIgnoreCase))
        {
            await PublishParkingStateAsync(LoadDb());
        }
        else if (topic.Equals("parking/heartbeat", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"[MQTT HEARTBEAT] ESP32 Online: {payload}");
            await BroadcastRealtimeAsync("HEARTBEAT", new { status = "online", payload = payload });
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[MQTT DISPATCH ERROR] Topic: {topic}, Error: {ex.Message}");
    }
};

// Khởi chạy MQTT Broker
mqttBroker.Start();

// ---------------- WEBSOCKET REALTIME ENDPOINT ----------------
app.Map("/ws", async context =>
{
    if (context.WebSockets.IsWebSocketRequest)
    {
        using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
        lock (wsLock)
        {
            activeWebSockets.Add(webSocket);
        }
        Console.WriteLine($"[WEBSOCKET] Web Dashboard đã kết nối! Tổng số kết nối: {activeWebSockets.Count}");

        // Gửi ngay trạng thái ban đầu cho client
        var db = LoadDb();
        var initMsg = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            @event = "INIT_STATE",
            data = new { slots = db.Slots, sessions = db.Sessions.Where(s => s.Status == "active").ToList() }
        }));
        await webSocket.SendAsync(new ArraySegment<byte>(initMsg), WebSocketMessageType.Text, true, CancellationToken.None);

        var buffer = new byte[1024 * 4];
        while (webSocket.State == WebSocketState.Open)
        {
            var result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client đóng kết nối", CancellationToken.None);
            }
        }

        lock (wsLock)
        {
            activeWebSockets.Remove(webSocket);
        }
        Console.WriteLine($"[WEBSOCKET] Web Dashboard đã ngắt kết nối. Còn lại: {activeWebSockets.Count}");
    }
    else
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
    }
});

// ---------------- REST API ENDPOINTS ----------------
app.MapGet("/health", () => Results.Ok(new
{
    status = "online",
    service = "Smart Parking Standalone Backend (.NET 9)",
    mqtt = "MQTT 3.1.1 Broker Embedded on Port 1883",
    realtime = "WebSockets Enabled (ws://127.0.0.1:5000/ws)",
    time = DateTime.UtcNow
}));

// 1. Vị trí đỗ xe
app.MapGet("/api/slots", () =>
{
    var db = LoadDb();
    return Results.Ok(new { status = "success", data = db.Slots });
});

app.MapPost("/api/slots/{slotCode}", async (string slotCode, UpdateSlotDto dto) =>
{
    await ProcessSlotUpdateAsync(slotCode, dto.IsOccupied, dto.DistanceCm);
    return Results.Ok(new { status = "success", message = $"Đã cập nhật {slotCode}" });
});

// 2. Xe đang trong bãi
app.MapGet("/api/sessions/active", () =>
{
    var db = LoadDb();
    var active = db.Sessions.Where(s => s.Status == "active").ToList();
    return Results.Ok(new { status = "success", data = active });
});

// 3. Quẹt thẻ RFID (Cổng Vào / Cổng Ra)
app.MapPost("/api/sessions/scan", async (ScanCardDto dto) =>
{
    var result = await ProcessScanCardAsync(dto.Uid, dto.Gate);
    return Results.Ok(result);
});

// 4. Điều khiển ngoại vi (Barrier & Buzzer)
app.MapPost("/api/controls/barrier", async (BarrierControlDto dto) =>
{
    Console.WriteLine($"[WEB CONTROL] Lệnh Barrier từ Web: Cổng {dto.Gate} => {dto.Command.ToUpper()}");
    var res = new { gate = dto.Gate, command = dto.Command, timestamp = DateTime.UtcNow };
    await BroadcastRealtimeAsync("BARRIER_CONTROL", res);

    // Phát lệnh MQTT xuống ESP32
    var mqttPayload = JsonSerializer.Serialize(new { gate = dto.Gate, command = dto.Command.ToLower() });
    await mqttBroker.PublishAsync("parking/barrier/control", mqttPayload);

    return Results.Ok(new { status = "success", message = $"Đã gửi lệnh {dto.Command} tới Cổng {dto.Gate}", data = res });
});

app.MapPost("/api/controls/buzzer", async (BuzzerControlDto dto) =>
{
    Console.WriteLine($"[WEB CONTROL] Lệnh Còi từ Web: {dto.State.ToUpper()}");
    var res = new { state = dto.State, timestamp = DateTime.UtcNow };
    await BroadcastRealtimeAsync("BUZZER_CONTROL", res);

    // Phát lệnh MQTT xuống ESP32
    var mqttPayload = JsonSerializer.Serialize(new { state = dto.State.ToLower() });
    await mqttBroker.PublishAsync("parking/buzzer/control", mqttPayload);

    return Results.Ok(new { status = "success", message = $"Đã gửi lệnh còi: {dto.State}", data = res });
});

// 5. Báo cáo doanh thu
app.MapGet("/api/reports/revenue", () =>
{
    var db = LoadDb();
    int totalRev = db.History.Sum(h => h.TotalFee ?? 0);
    int totalOut = db.History.Count;
    int totalIn = totalOut + db.Sessions.Count;
    int avgDur = totalOut > 0 ? (int)db.History.Average(h => h.DurationSec ?? 0) : 0;

    return Results.Ok(new
    {
        status = "success",
        summary = new
        {
            total_records = db.History.Count,
            total_revenue = totalRev,
            total_in = totalIn,
            total_out = totalOut,
            avg_duration = avgDur
        },
        history = db.History.TakeLast(50).Reverse().ToList()
    });
});

// Helper gán/gỡ thẻ từ vật lý cho tài khoản người dùng
(bool ok, string message, UserModel? user, CardModel? card) AssignCardToUserInternal(DatabaseModel db, string username, string? rawCardUid, bool force = false)
{
    var user = db.Users.FirstOrDefault(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
    if (user == null)
    {
        return (false, $"Không tìm thấy tài khoản '{username}'.", null, null);
    }

    string uid = (rawCardUid ?? "").Trim().ToUpper();
    string oldUid = (user.CardUid ?? "").Trim().ToUpper();

    // Trường hợp gỡ thẻ khỏi tài khoản
    if (string.IsNullOrEmpty(uid))
    {
        user.CardUid = "";
        if (!string.IsNullOrEmpty(oldUid))
        {
            var oldCard = db.Cards.FirstOrDefault(c => c.Uid.Equals(oldUid, StringComparison.OrdinalIgnoreCase));
            if (oldCard != null && !db.Users.Any(u => !u.Username.Equals(user.Username, StringComparison.OrdinalIgnoreCase) && u.CardUid.Equals(oldUid, StringComparison.OrdinalIgnoreCase)))
            {
                oldCard.OwnerName = "Khách vãng lai";
                oldCard.LicensePlate = "";
            }
        }
        SaveDb(db);
        return (true, $"Đã gỡ thẻ khỏi tài khoản '{user.Username}'.", user, null);
    }

    // Kiểm tra xem thẻ vật lý này có đang gắn cho tài khoản khác hay không
    var otherOwner = db.Users.FirstOrDefault(u =>
        !u.Username.Equals(user.Username, StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrEmpty(u.CardUid) &&
        u.CardUid.Equals(uid, StringComparison.OrdinalIgnoreCase));

    if (otherOwner != null)
    {
        if (!force)
        {
            return (false, $"Thẻ {uid} đang được gắn cho tài khoản '{otherOwner.Username}' ({otherOwner.FullName} - {otherOwner.LicensePlate})!", null, null);
        }
        otherOwner.CardUid = "";
    }

    // Giải phóng thông tin thẻ cũ nếu user đổi sang thẻ mới
    if (!string.IsNullOrEmpty(oldUid) && !oldUid.Equals(uid, StringComparison.OrdinalIgnoreCase))
    {
        var oldCard = db.Cards.FirstOrDefault(c => c.Uid.Equals(oldUid, StringComparison.OrdinalIgnoreCase));
        if (oldCard != null && !db.Users.Any(u => !u.Username.Equals(user.Username, StringComparison.OrdinalIgnoreCase) && u.CardUid.Equals(oldUid, StringComparison.OrdinalIgnoreCase)))
        {
            oldCard.OwnerName = "Khách vãng lai";
            oldCard.LicensePlate = "";
        }
    }

    user.CardUid = uid;

    // Đồng bộ mã thẻ mới cho lịch đặt trước nếu khách đặt trước khi Admin gán thẻ
    foreach (var bs in db.Sessions.Where(s => s.Status == "booked" &&
        ((!string.IsNullOrWhiteSpace(user.LicensePlate) && !string.IsNullOrWhiteSpace(s.LicensePlate) && s.LicensePlate.Equals(user.LicensePlate, StringComparison.OrdinalIgnoreCase)) ||
         (!string.IsNullOrWhiteSpace(s.OwnerName) && (s.OwnerName.Equals(user.Username, StringComparison.OrdinalIgnoreCase) || s.OwnerName.Equals(user.FullName, StringComparison.OrdinalIgnoreCase))))))
    {
        bs.CardUid = uid;
    }

    var card = db.Cards.FirstOrDefault(c => c.Uid.Equals(uid, StringComparison.OrdinalIgnoreCase));
    if (card == null)
    {
        card = new CardModel
        {
            Uid = uid,
            CardType = user.Role == "admin" ? "vip" : "standard",
            LicensePlate = user.LicensePlate,
            OwnerName = user.FullName
        };
        db.Cards.Add(card);
    }
    else
    {
        card.LicensePlate = user.LicensePlate;
        card.OwnerName = user.FullName;
    }

    SaveDb(db);
    return (true, $"Đã tích hợp thẻ {uid} với tài khoản '{user.Username}' (Xe {user.LicensePlate})!", user, card);
}

// 6. Quản lý Tài khoản & Xác thực người dùng (Auth)
app.MapPost("/api/auth/register", async (RegisterDto dto) =>
{
    var db = LoadDb();
    string uname = (dto.Username ?? "").Trim().ToLower();
    string pass = (dto.Password ?? "").Trim();
    if (string.IsNullOrEmpty(uname) || string.IsNullOrEmpty(pass))
    {
        return Results.BadRequest(new { status = "error", message = "Vui lòng nhập tên đăng nhập và mật khẩu!" });
    }

    if (db.Users.Any(u => u.Username.Equals(uname, StringComparison.OrdinalIgnoreCase)))
    {
        return Results.BadRequest(new { status = "error", message = "Tên đăng nhập đã tồn tại trong hệ thống!" });
    }

    string cardUid = !string.IsNullOrWhiteSpace(dto.CardUid) ? dto.CardUid.Trim().ToUpper() : "";
    if (!string.IsNullOrEmpty(cardUid))
    {
        var owner = db.Users.FirstOrDefault(u => !string.IsNullOrEmpty(u.CardUid) && u.CardUid.Equals(cardUid, StringComparison.OrdinalIgnoreCase));
        if (owner != null)
        {
            return Results.BadRequest(new { status = "error", message = $"Thẻ {cardUid} đã được cấp cho tài khoản '{owner.Username}'!" });
        }
    }

    string plate = (dto.LicensePlate ?? "").Trim().ToUpper();
    if (string.IsNullOrEmpty(plate)) plate = $"43A-{Random.Shared.Next(100, 999)}.{Random.Shared.Next(10, 99)}";
    string fullName = !string.IsNullOrEmpty(dto.FullName) ? dto.FullName.Trim() : uname;

    var newUser = new UserModel
    {
        Username = uname,
        Password = pass,
        FullName = fullName,
        Role = "user",
        Balance = 150000,
        LicensePlate = plate,
        CardUid = cardUid,
        CreatedAt = DateTime.UtcNow.ToString("o")
    };
    db.Users.Add(newUser);

    if (!string.IsNullOrEmpty(cardUid))
    {
        var card = db.Cards.FirstOrDefault(c => c.Uid.Equals(cardUid, StringComparison.OrdinalIgnoreCase));
        if (card == null)
        {
            db.Cards.Add(new CardModel
            {
                Uid = cardUid,
                CardType = "standard",
                LicensePlate = plate,
                OwnerName = fullName
            });
        }
        else
        {
            card.LicensePlate = plate;
            card.OwnerName = fullName;
        }
    }

    SaveDb(db);
    await BroadcastRealtimeAsync("USERS_UPDATED", db.Users);
    await BroadcastRealtimeAsync("CARDS_UPDATED", db.Cards);

    string regMessage = !string.IsNullOrEmpty(cardUid)
        ? $"Đăng ký thành công! Tài khoản đã tích hợp thẻ {cardUid} với biển số {plate}."
        : $"Đăng ký thành công! Vui lòng đưa thẻ từ vật lý cho Admin quẹt gán vào tài khoản ({plate}).";

    return Results.Ok(new
    {
        status = "success",
        message = regMessage,
        user = newUser,
        card = !string.IsNullOrEmpty(cardUid) ? new { uid = cardUid, license_plate = plate, owner_name = fullName } : null
    });
});

app.MapPost("/api/auth/login", (LoginDto dto) =>
{
    var db = LoadDb();
    string uname = (dto.Username ?? "").Trim().ToLower();
    string pass = (dto.Password ?? "").Trim();

    var user = db.Users.FirstOrDefault(u => u.Username.Equals(uname, StringComparison.OrdinalIgnoreCase) && u.Password == pass);
    if (user == null)
    {
        if (uname == "admin" && pass == "123456")
        {
            user = new UserModel { Username = "admin", Role = "admin", FullName = "Quản trị viên", Balance = 500000, CardUid = "F4E5D6C7", LicensePlate = "ADMIN-CAR" };
        }
        else
        {
            return Results.BadRequest(new { status = "error", message = "Sai tên đăng nhập hoặc mật khẩu!" });
        }
    }

    return Results.Ok(new { status = "success", user = user });
});

app.MapGet("/api/users", () =>
{
    var db = LoadDb();
    return Results.Ok(new { status = "success", data = db.Users });
});

app.MapDelete("/api/users/{username}", async (string username) =>
{
    var db = LoadDb();
    var u = db.Users.FirstOrDefault(x => x.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
    if (u != null)
    {
        if (u.Role == "admin") return Results.BadRequest(new { status = "error", message = "Không thể xóa tài khoản Admin!" });
        if (!string.IsNullOrEmpty(u.CardUid))
        {
            var c = db.Cards.FirstOrDefault(x => x.Uid.Equals(u.CardUid, StringComparison.OrdinalIgnoreCase));
            if (c != null)
            {
                c.OwnerName = "Khách vãng lai";
                c.LicensePlate = "";
            }
        }
        db.Users.Remove(u);
        SaveDb(db);
        await BroadcastRealtimeAsync("USERS_UPDATED", db.Users);
        await BroadcastRealtimeAsync("CARDS_UPDATED", db.Cards);
        return Results.Ok(new { status = "success", message = $"Đã xóa tài khoản {username} và thu hồi thẻ (nếu có)" });
    }
    return Results.NotFound(new { status = "error", message = "Không tìm thấy người dùng" });
});

app.MapPost("/api/cards/enroll/start", (EnrollStartDto dto) =>
{
    var db = LoadDb();
    var user = db.Users.FirstOrDefault(u => u.Username.Equals(dto.Username, StringComparison.OrdinalIgnoreCase));
    if (user == null) return Results.NotFound(new { status = "error", message = "Không tìm thấy người dùng!" });

    lock (enrollLock)
    {
        pendingEnrollUsername = user.Username;
        pendingEnrollExpiresAt = DateTime.UtcNow.AddSeconds(60);
    }

    Console.WriteLine($"[ENROLL START] Đang chờ quẹt thẻ thật trên đầu đọc RFID cho '{user.Username}' ({user.LicensePlate}) trong 60s...");
    return Results.Ok(new
    {
        status = "success",
        message = $"Đang chờ quẹt thẻ trên đầu đọc RFID cho {user.FullName}...",
        username = user.Username,
        full_name = user.FullName,
        license_plate = user.LicensePlate,
        timeout_sec = 60
    });
});

app.MapPost("/api/cards/enroll/cancel", () =>
{
    lock (enrollLock)
    {
        pendingEnrollUsername = null;
        pendingEnrollExpiresAt = null;
    }
    Console.WriteLine("[ENROLL CANCEL] Đã tắt chế độ chờ quẹt gán thẻ.");
    return Results.Ok(new { status = "success", message = "Đã hủy chế độ chờ quẹt thẻ" });
});

app.MapPost("/api/users/assign-card", async (AssignCardDto dto) =>
{
    var db = LoadDb();
    var (ok, msg, updatedUser, _) = AssignCardToUserInternal(db, dto.Username, dto.CardUid, dto.Force);
    if (!ok) return Results.BadRequest(new { status = "error", message = msg });

    lock (enrollLock)
    {
        if (!string.IsNullOrEmpty(pendingEnrollUsername) && pendingEnrollUsername.Equals(dto.Username, StringComparison.OrdinalIgnoreCase))
        {
            pendingEnrollUsername = null;
            pendingEnrollExpiresAt = null;
        }
    }

    if (updatedUser != null) await BroadcastRealtimeAsync("USER_UPDATE", updatedUser);
    await BroadcastRealtimeAsync("USERS_UPDATED", db.Users);
    await BroadcastRealtimeAsync("CARDS_UPDATED", db.Cards);

    return Results.Ok(new { status = "success", message = msg, user = updatedUser });
});

app.MapPost("/api/users/topup", async (TopupDto dto) =>
{
    var db = LoadDb();
    string adminName = (dto.AdminUsername ?? "").Trim();
    var adminUser = db.Users.FirstOrDefault(x =>
        x.Username.Equals(adminName, StringComparison.OrdinalIgnoreCase) &&
        x.Role.Equals("admin", StringComparison.OrdinalIgnoreCase));

    if (adminUser == null)
    {
        return Results.Json(new
        {
            status = "error",
            message = "Không có quyền thực hiện! Chỉ Admin mới được phép nạp tiền vào ví khách hàng."
        }, statusCode: StatusCodes.Status403Forbidden);
    }

    if (dto.Amount <= 0 || dto.Amount > 50000000)
    {
        return Results.BadRequest(new { status = "error", message = "Số tiền nạp không hợp lệ (từ 1 VNĐ đến 50.000.000 VNĐ)!" });
    }

    var u = db.Users.FirstOrDefault(x => x.Username.Equals(dto.Username, StringComparison.OrdinalIgnoreCase));
    if (u != null)
    {
        u.Balance += dto.Amount;
        SaveDb(db);
        Console.WriteLine($"[ADMIN TOPUP] Admin '{adminUser.Username}' đã nạp {dto.Amount:N0} VNĐ vào ví '{u.Username}'. Số dư mới: {u.Balance:N0} VNĐ");
        await BroadcastRealtimeAsync("USER_UPDATE", u);
        await BroadcastRealtimeAsync("USERS_UPDATED", db.Users);
        return Results.Ok(new { status = "success", message = $"Đã nạp {dto.Amount:N0} VNĐ vào ví {u.FullName} ({u.Username})!", user = u });
    }
    return Results.NotFound(new { status = "error", message = "Không tìm thấy người dùng" });
});

app.MapGet("/api/cards", () =>
{
    var db = LoadDb();
    return Results.Ok(new { status = "success", data = db.Cards });
});

app.MapPost("/api/cards", (RegisterCardDto dto) =>
{
    var db = LoadDb();
    string uid = (dto.Uid ?? "").Trim().ToUpper();
    if (string.IsNullOrEmpty(uid)) return Results.BadRequest(new { status = "error", message = "Mã UID không hợp lệ" });

    var existing = db.Cards.FirstOrDefault(c => c.Uid.Equals(uid, StringComparison.OrdinalIgnoreCase));
    if (existing == null)
    {
        existing = new CardModel { Uid = uid, LicensePlate = dto.LicensePlate ?? "", OwnerName = dto.OwnerName ?? "", CardType = dto.CardType ?? "standard" };
        db.Cards.Add(existing);
    }
    else
    {
        existing.LicensePlate = dto.LicensePlate ?? existing.LicensePlate;
        existing.OwnerName = dto.OwnerName ?? existing.OwnerName;
        if (!string.IsNullOrEmpty(dto.CardType)) existing.CardType = dto.CardType;
    }
    SaveDb(db);
    return Results.Ok(new { status = "success", message = "Đã lưu thẻ từ RFID", card = existing });
});

app.MapPost("/api/slots/release/{slotCode}", async (string slotCode) =>
{
    var db = LoadDb();
    var slot = db.Slots.FirstOrDefault(s => s.SlotCode.Equals(slotCode, StringComparison.OrdinalIgnoreCase));
    if (slot != null)
    {
        slot.Status = "free";
        slot.Occupant = null;
        slot.LicensePlate = null;
        slot.IsValidCar = false;
        slot.Warning = null;
        slot.CurrentDistance = 120;
        slot.UpdatedAt = DateTime.UtcNow.ToString("o");
        var active = db.Sessions.FirstOrDefault(s => s.SlotCode == slot.SlotCode && (s.Status == "active" || s.Status == "booked"));
        if (active != null)
        {
            if (active.Status == "booked")
            {
                db.Sessions.Remove(active);
            }
            else
            {
                DateTimeOffset releaseUtc = DateTimeOffset.UtcNow;
                var (durSec, totalFee) = CalculateSessionFee(active.CheckInTime, releaseUtc, db.Tariff);
                active.DurationSec = durSec;
                active.TotalFee = totalFee;
                active.Status = "completed";
                active.CheckOutTime = releaseUtc.UtcDateTime.ToString("o");
                db.History.Add(active);
                db.Sessions.Remove(active);
            }
        }
        SaveDb(db);
        await BroadcastRealtimeAsync("SLOTS_STATE", db.Slots);
        await PublishParkingStateAsync(db);
        return Results.Ok(new { status = "success", message = $"Đã giải phóng ô {slotCode}" });
    }
    return Results.NotFound(new { status = "error", message = "Không tìm thấy ô đỗ" });
});

app.MapPost("/api/slots/book", async (BookSlotDto dto) =>
{
    var db = LoadDb();
    var slot = db.Slots.FirstOrDefault(s => s.SlotCode.Equals(dto.SlotCode, StringComparison.OrdinalIgnoreCase));
    if (slot == null) return Results.NotFound(new { status = "error", message = "Không tìm thấy ô đỗ" });

    var user = db.Users.FirstOrDefault(u => u.Username.Equals(dto.Username, StringComparison.OrdinalIgnoreCase));
    string plate = (!string.IsNullOrWhiteSpace(dto.LicensePlate) ? dto.LicensePlate : (user?.LicensePlate ?? "")).Trim().ToUpper();
    string cardUid = !string.IsNullOrWhiteSpace(user?.CardUid) ? user.CardUid.Trim().ToUpper() : ("BOOKED-" + (user?.Username ?? dto.Username));

    // Kiểm tra xe đã ở trong bãi hoặc đã có lịch đặt trước chưa
    var existingActive = db.Sessions.FirstOrDefault(s => s.Status == "active" &&
        ((!string.IsNullOrWhiteSpace(user?.CardUid) && s.CardUid.Equals(user.CardUid, StringComparison.OrdinalIgnoreCase)) ||
         (!string.IsNullOrWhiteSpace(plate) && !string.IsNullOrWhiteSpace(s.LicensePlate) && s.LicensePlate.Equals(plate, StringComparison.OrdinalIgnoreCase))));
    if (existingActive != null)
    {
        return Results.BadRequest(new { status = "error", message = $"Xe {plate} hiện đang đỗ tại ô {existingActive.SlotCode}, không thể đặt thêm chỗ!" });
    }

    var existingBooked = db.Sessions.FirstOrDefault(s => s.Status == "booked" &&
        ((!string.IsNullOrWhiteSpace(user?.CardUid) && s.CardUid.Equals(user.CardUid, StringComparison.OrdinalIgnoreCase)) ||
         (!string.IsNullOrWhiteSpace(plate) && !string.IsNullOrWhiteSpace(s.LicensePlate) && s.LicensePlate.Equals(plate, StringComparison.OrdinalIgnoreCase))));
    if (existingBooked != null)
    {
        return Results.BadRequest(new { status = "error", message = $"Bạn đã đặt trước ô {existingBooked.SlotCode} rồi! Hãy đến quẹt thẻ vào cổng hoặc hủy đặt chỗ cũ." });
    }

    bool slotBusy = !slot.Status.Equals("free", StringComparison.OrdinalIgnoreCase) ||
                    db.Sessions.Any(s => (s.Status == "active" || s.Status == "booked") &&
                        !string.IsNullOrEmpty(s.SlotCode) &&
                        s.SlotCode.Equals(slot.SlotCode, StringComparison.OrdinalIgnoreCase));
    if (slotBusy)
    {
        return Results.BadRequest(new { status = "error", message = "Ô đỗ đã có xe, đã được đặt trước hoặc đang có vật cản!" });
    }

    slot.Status = "assigned";
    slot.Occupant = plate;
    slot.LicensePlate = plate;
    slot.IsValidCar = false;
    slot.Warning = null;
    slot.CurrentDistance = 120;
    slot.UpdatedAt = DateTime.UtcNow.ToString("o");

    var newSession = new SessionModel
    {
        Id = db.Sessions.Count + db.History.Count + 1,
        SessionCode = Guid.NewGuid().ToString("N"),
        CardUid = cardUid,
        SlotCode = slot.SlotCode,
        CheckInTime = DateTime.UtcNow.ToString("o"),
        Status = "booked", // Trạng thái ĐẶT TRƯỚC - chưa tính là đã vào bãi cho tới khi quẹt thẻ Cổng Vào
        GateIn = 1,
        LicensePlate = plate,
        OwnerName = user?.FullName ?? dto.Username
    };
    db.Sessions.Add(newSession);
    SaveDb(db);

    Console.WriteLine($"[BOOKING] Khách '{user?.FullName ?? dto.Username}' (Xe {plate}, Thẻ {cardUid}) đã đặt trước ô {slot.SlotCode}");
    await BroadcastRealtimeAsync("SLOTS_STATE", db.Slots);
    await PublishParkingStateAsync(db);
    return Results.Ok(new { status = "success", message = $"Đặt trước ô {slot.SlotCode} thành công! Khi tới bãi, bạn chỉ cần quẹt thẻ ở Cổng Vào để mở barrier.", session = newSession });
});

app.MapPost("/api/slots/cancel-book", async (CancelBookDto dto) =>
{
    var db = LoadDb();
    var user = db.Users.FirstOrDefault(u => u.Username.Equals(dto.Username, StringComparison.OrdinalIgnoreCase));
    var booked = db.Sessions.FirstOrDefault(s =>
        s.Status == "booked" &&
        !string.IsNullOrEmpty(s.SlotCode) &&
        s.SlotCode.Equals(dto.SlotCode, StringComparison.OrdinalIgnoreCase) &&
        ((user != null && !string.IsNullOrEmpty(user.CardUid) && s.CardUid.Equals(user.CardUid, StringComparison.OrdinalIgnoreCase)) ||
         (user != null && !string.IsNullOrEmpty(user.LicensePlate) && !string.IsNullOrEmpty(s.LicensePlate) && s.LicensePlate.Equals(user.LicensePlate, StringComparison.OrdinalIgnoreCase)) ||
         (s.OwnerName != null && (s.OwnerName.Equals(dto.Username, StringComparison.OrdinalIgnoreCase) || (user != null && s.OwnerName.Equals(user.FullName, StringComparison.OrdinalIgnoreCase))))));

    if (booked == null)
    {
        return Results.BadRequest(new { status = "error", message = "Không tìm thấy lượt đặt trước hợp lệ cho ô này!" });
    }

    var slot = db.Slots.FirstOrDefault(s => s.SlotCode.Equals(dto.SlotCode, StringComparison.OrdinalIgnoreCase));
    if (slot != null)
    {
        slot.Status = "free";
        slot.Occupant = null;
        slot.LicensePlate = null;
        slot.IsValidCar = false;
        slot.Warning = null;
        slot.UpdatedAt = DateTime.UtcNow.ToString("o");
    }

    db.Sessions.Remove(booked);
    SaveDb(db);
    Console.WriteLine($"[BOOKING CANCEL] Khách '{dto.Username}' đã hủy đặt trước ô {dto.SlotCode}");
    await BroadcastRealtimeAsync("SLOTS_STATE", db.Slots);
    await PublishParkingStateAsync(db);
    return Results.Ok(new { status = "success", message = $"Đã hủy đặt chỗ ô {dto.SlotCode}!" });
});

app.MapGet("/api/logs", (string? username) =>
{
    var db = LoadDb();
    UserModel? filterUser = null;
    if (!string.IsNullOrWhiteSpace(username))
    {
        var candidate = db.Users.FirstOrDefault(u => u.Username.Equals(username.Trim(), StringComparison.OrdinalIgnoreCase));
        if (candidate != null && !candidate.Role.Equals("admin", StringComparison.OrdinalIgnoreCase))
        {
            filterUser = candidate;
        }
    }

    bool IsRecordOwnedByFilterUser(string? licensePlate, string? ownerName)
    {
        if (filterUser == null) return true;
        if (!string.IsNullOrWhiteSpace(filterUser.LicensePlate) &&
            !string.IsNullOrWhiteSpace(licensePlate) &&
            licensePlate.Trim().Equals(filterUser.LicensePlate.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!string.IsNullOrWhiteSpace(ownerName) &&
            !ownerName.Trim().Equals("Khách vãng lai", StringComparison.OrdinalIgnoreCase) &&
            (ownerName.Trim().Equals(filterUser.Username, StringComparison.OrdinalIgnoreCase) ||
             (!string.IsNullOrWhiteSpace(filterUser.FullName) && ownerName.Trim().Equals(filterUser.FullName.Trim(), StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }
        return false;
    }

    var all = new List<object>();
    foreach (var h in db.History.TakeLast(100).Reverse())
    {
        if (!IsRecordOwnedByFilterUser(h.LicensePlate, h.OwnerName)) continue;
        all.Add(new
        {
            plate = h.LicensePlate ?? "Chưa rõ",
            slot = h.SlotCode ?? "--",
            timeIn = DateTimeOffset.TryParse(h.CheckInTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var tIn) ? tIn.ToLocalTime().ToString("HH:mm:ss") : h.CheckInTime,
            timeOut = DateTimeOffset.TryParse(h.CheckOutTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var tOut) ? tOut.ToLocalTime().ToString("HH:mm:ss") : "--:--:--",
            fee = $"{(h.TotalFee ?? 0):N0} VNĐ",
            numericFee = h.TotalFee ?? 0,
            status = "Đã ra",
            username = h.OwnerName ?? "Khách vãng lai",
            cardUid = h.CardUid,
            dateKey = DateTimeOffset.TryParse(h.CheckInTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var dIn) ? dIn.ToLocalTime().ToString("yyyy-MM-dd") : "",
            dateDisplay = DateTimeOffset.TryParse(h.CheckInTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var ddIn) ? ddIn.ToLocalTime().ToString("dd/MM/yyyy") : ""
        });
    }
    foreach (var s in db.Sessions.Where(x => x.Status == "active" || x.Status == "booked"))
    {
        if (!IsRecordOwnedByFilterUser(s.LicensePlate, s.OwnerName)) continue;
        bool isBooked = s.Status == "booked";
        all.Insert(0, new
        {
            plate = s.LicensePlate ?? "Chưa rõ",
            slot = s.SlotCode ?? "--",
            timeIn = DateTimeOffset.TryParse(s.CheckInTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var tIn) ? tIn.ToLocalTime().ToString("HH:mm:ss") : s.CheckInTime,
            timeOut = "--:--:--",
            fee = isBooked ? "Chờ vào bãi" : "Đang đỗ",
            numericFee = 0,
            status = isBooked ? "Đã đặt trước" : "Đang đỗ",
            username = s.OwnerName ?? "Khách vãng lai",
            cardUid = s.CardUid,
            dateKey = DateTimeOffset.TryParse(s.CheckInTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var dIn) ? dIn.ToLocalTime().ToString("yyyy-MM-dd") : "",
            dateDisplay = DateTimeOffset.TryParse(s.CheckInTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var ddIn) ? ddIn.ToLocalTime().ToString("dd/MM/yyyy") : ""
        });
    }
    return Results.Ok(new { status = "success", data = all });
});

Console.WriteLine("======================================================");
Console.WriteLine("🚀 SMART PARKING STANDALONE BACKEND (.NET 9)");
Console.WriteLine("📡 Server HTTP:       http://0.0.0.0:5000");
Console.WriteLine("⚡ WebSocket Realtime: ws://127.0.0.1:5000/ws");
Console.WriteLine("📫 MQTT Broker 3.1.1:  mqtt://0.0.0.0:1883");
Console.WriteLine("📁 Database:          database/smart_parking.json (EMBEDDED)");
Console.WriteLine("======================================================");

app.Run();

// ---------------- DATA MODELS ----------------
public class DatabaseModel
{
    [JsonPropertyName("slots")] public List<SlotModel> Slots { get; set; } = new();
    [JsonPropertyName("sessions")] public List<SessionModel> Sessions { get; set; } = new();
    [JsonPropertyName("history")] public List<SessionModel> History { get; set; } = new();
    [JsonPropertyName("cards")] public List<CardModel> Cards { get; set; } = new();
    [JsonPropertyName("users")] public List<UserModel> Users { get; set; } = new();
    [JsonPropertyName("tariff")] public TariffModel Tariff { get; set; } = new();
}

public class UserModel
{
    [JsonPropertyName("username")] public string Username { get; set; } = "";
    [JsonPropertyName("password")] public string Password { get; set; } = "";
    [JsonPropertyName("full_name")] public string FullName { get; set; } = "";
    [JsonPropertyName("role")] public string Role { get; set; } = "user";
    [JsonPropertyName("balance")] public int Balance { get; set; } = 150000;
    [JsonPropertyName("license_plate")] public string LicensePlate { get; set; } = "";
    [JsonPropertyName("card_uid")] public string CardUid { get; set; } = "";
    [JsonPropertyName("created_at")] public string CreatedAt { get; set; } = "";
}

public class SlotModel
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("slot_code")] public string SlotCode { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "free";
    [JsonPropertyName("current_distance")] public int CurrentDistance { get; set; }
    [JsonPropertyName("updated_at")] public string UpdatedAt { get; set; } = "";
    [JsonPropertyName("occupant")] public string? Occupant { get; set; }
    [JsonPropertyName("license_plate")] public string? LicensePlate { get; set; }
    [JsonPropertyName("is_valid_car")] public bool IsValidCar { get; set; }
    [JsonPropertyName("warning")] public string? Warning { get; set; }
}

public class SessionModel
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("session_code")] public string SessionCode { get; set; } = "";
    [JsonPropertyName("card_uid")] public string CardUid { get; set; } = "";
    [JsonPropertyName("slot_code")] public string? SlotCode { get; set; }
    [JsonPropertyName("check_in_time")] public string CheckInTime { get; set; } = "";
    [JsonPropertyName("check_out_time")] public string? CheckOutTime { get; set; }
    [JsonPropertyName("duration_sec")] public int? DurationSec { get; set; }
    [JsonPropertyName("total_fee")] public int? TotalFee { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "active";
    [JsonPropertyName("gate_in")] public int GateIn { get; set; } = 1;
    [JsonPropertyName("gate_out")] public int? GateOut { get; set; }
    [JsonPropertyName("license_plate")] public string? LicensePlate { get; set; }
    [JsonPropertyName("owner_name")] public string? OwnerName { get; set; }
}

public class CardModel
{
    [JsonPropertyName("uid")] public string Uid { get; set; } = "";
    [JsonPropertyName("card_type")] public string CardType { get; set; } = "standard";
    [JsonPropertyName("license_plate")] public string LicensePlate { get; set; } = "";
    [JsonPropertyName("owner_name")] public string OwnerName { get; set; } = "";
}

public class TariffModel
{
    [JsonPropertyName("block_duration_sec")] public int BlockDurationSec { get; set; } = 60;
    [JsonPropertyName("fee_per_block")] public int FeePerBlock { get; set; } = 5000;
}

public record UpdateSlotDto(bool IsOccupied, int DistanceCm);
public record ScanCardDto(string Uid, int Gate);
public record BarrierControlDto(int Gate, string Command);
public record BuzzerControlDto(string State);
public record RegisterDto(string Username, string Password, string? FullName, string? LicensePlate, string? CardUid);
public record LoginDto(string Username, string Password);
public record TopupDto(string Username, int Amount, string? AdminUsername = null);
public record BookSlotDto(string SlotCode, string LicensePlate, string Username);
public record CancelBookDto(string SlotCode, string Username);
public record RegisterCardDto(string Uid, string? LicensePlate, string? OwnerName, string? CardType);
public record EnrollStartDto(string Username);
public record AssignCardDto(string Username, string? CardUid, bool Force = false);
