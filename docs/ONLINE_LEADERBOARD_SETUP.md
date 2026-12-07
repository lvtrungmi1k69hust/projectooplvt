# Hướng dẫn bật Bảng Xếp Hạng Online Dùng Chung (Firebase Realtime Database)

Mặc định khi chưa gắn đường dẫn Firebase, MiniNecesse chạy ở chế độ **Local Only** (`Saves/highscore.json`). Sau khi làm 4 bước dưới đây (~3 phút, **miễn phí**, không cần thuê server hay tự ngủ như gói free SQL), **mọi máy tính** mở file `.exe` đều sẽ gửi điểm và xem chung **duy nhất 1 bảng xếp hạng toàn cầu** (đủ 40 bảng lọc `2 Mode × 4 Độ khó × 5 Map`).

---

## Bước 1: Tạo Firebase Realtime Database miễn phí
1. Truy cập [Firebase Console](https://console.firebase.google.com/) và đăng nhập bằng tài khoản Google.
2. Bấm **Create a project** (hoặc **Add project**), đặt tên tùy ý (ví dụ `mininecesse-leaderboard`), tắt Google Analytics nếu không cần, rồi bấm **Create project**.
3. Ở menu bên trái, chọn **Build → Realtime Database → Create Database**.
4. Chọn khu vực **Singapore (`asia-southeast1`)** để tốc độ tại Việt Nam nhanh nhất, rồi chọn **Start in locked mode** và bấm **Enable**.
5. Copy đường dẫn database hiện ở tab **Data**, có dạng:
   ```text
   https://mininecesse-leaderboard-default-rtdb.asia-southeast1.firebasedatabase.app
   ```

---

## Bước 2: Dán Rules bảo mật (chống ghi đè / xóa điểm)
1. Trong **Realtime Database**, chuyển sang tab **Rules**.
2. Xóa nội dung mặc định, copy toàn bộ nội dung file [`docs/firebase_database_rules.json`](firebase_database_rules.json) dán vào, rồi bấm **Publish**.
   - Rule này cho phép mọi người chơi **đọc** bảng xếp hạng và **thêm lượt điểm mới hợp lệ** (`!data.exists()`), nhưng **không ai sửa hay xóa** được điểm đã ghi của người khác.

---

## Bước 3: Gắn link Firebase vào Game (chọn 1 trong 2 cách)

### Cách A — Gắn thẳng vào bản build để gửi bạn bè chơi ngay (Khuyên dùng)
1. Mở file [`src/MiniNecesse.Data/DataAssets/leaderboard.json`](../src/MiniNecesse.Data/DataAssets/leaderboard.json).
2. Dán đường dẫn ở Bước 1 vào trường `firebaseDatabaseUrl`:
   ```json
   {
     "provider": "FirebaseRealtimeDatabase",
     "firebaseDatabaseUrl": "https://mininecesse-leaderboard-default-rtdb.asia-southeast1.firebasedatabase.app",
     "rootPath": "leaderboards/v1",
     "timeoutSeconds": 6
   }
   ```
3. Build lại file `.exe` (xem Bước 4) rồi gửi cho bạn bè — bạn bè tải về mở lên là tự kết nối chung bảng xếp hạng ngay, **không cần cài đặt thêm gì**.

### Cách B — Test nhanh ngay trong Settings (không cần build lại)
1. Mở game → bấm **Settings** → ô **Online Leaderboard** → dán link Firebase ở Bước 1.
2. Bấm nút **Test** để kiểm tra kết nối thành công → bấm **Save**.
   *(Nếu bạn gửi thư mục game cho bạn bè, nhớ gửi kèm hoặc cấu hình theo Cách A để tất cả cùng trỏ về đúng 1 URL.)*

---

## Bước 4: Đóng gói bản `.exe` gửi bạn bè
Chạy lệnh đóng gói bản độc lập (Win x64):
```bash
dotnet publish src/MiniNecesse.App/MiniNecesse.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```
Gửi file `MiniNecesse.App.exe` (hoặc toàn bộ thư mục `publish/win-x64`) cho bạn bè.

---

## Cơ chế an toàn khi mất mạng
- Khi máy người chơi mất mạng tạm thời, điểm vẫn được **lưu cục bộ** vào `Saves/highscore.json` và xếp hàng chờ trong `Saves/highscore_pending.json`.
- Ngay khi có mạng trở lại và người chơi mở **High Scores** hoặc lưu điểm lần tiếp theo, game tự động đồng bộ toàn bộ điểm đang chờ lên Firebase mà **không tạo bản ghi trùng lặp**.
