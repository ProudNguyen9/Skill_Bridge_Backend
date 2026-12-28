# Thông báo đẩy trên trình duyệt (OneSignal)

Mọi thông báo ghi qua `INotificationWriter` sẽ được `OutboxProcessor` gửi thêm ra trình duyệt qua OneSignal,
kể cả khi người dùng không mở tab SkillBridge. App mobile vẫn dùng Expo Push như trước.

## Cấu hình

1. Tạo app tại <https://onesignal.com>, chọn nền tảng **Web**, kiểu tích hợp **Custom Code**.
2. **Site URL** phải trùng đúng origin của frontend. Nên tạo hai app OneSignal:
   - Dev: `http://localhost:5173` (đúng cổng đang chạy; bật tùy chọn coi localhost là secure origin nếu có).
   - Production: `https://<domain frontend>`.
3. Vào **Settings > Keys & IDs**, lấy **App ID** và tạo **App API Key**.
4. Điền vào `.env` của backend (hoặc secret của máy chủ), rồi khởi động lại backend:

```dotenv
OneSignal__Enabled=true
OneSignal__AppId=<App ID>
OneSignal__RestApiKey=<App API Key>
App__FrontendBaseUrl=http://localhost:5173
```

Frontend không cần biến môi trường: nó lấy App ID từ `GET /api/v1/notifications/web-push`.
Không commit App API Key và không đưa key này vào frontend.

## Kiểm tra

1. Đăng nhập, vào **Cài đặt > Thông báo**, bật **Thông báo đẩy trên trình duyệt** và cho phép khi trình duyệt hỏi.
2. Tạo một sự kiện có thông báo, ví dụ nhắn tin từ tài khoản khác. Thông báo tới sau khoảng 5 giây (chu kỳ outbox).
3. Nếu không thấy: xem log backend có dòng `OneSignal returned HTTP ...`, và mục **Audience > Subscriptions** trên OneSignal.

## Lưu ý

- Tắt "Thông báo Realtime In-App" trong Cài đặt cũng tắt luôn thông báo đẩy.
- External ID là HMAC của UserId với App API Key, nên người khác không thể đăng ký nhận hộ.
  Đổi App API Key thì người dùng cần mở lại web một lần để liên kết lại.
- Trên iPhone/iPad, Safari chỉ cho web push khi trang đã được thêm vào Màn hình chính và có web manifest (dự án chưa có).
