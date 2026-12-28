using System.Text.Json;
using DNTU.SkillBridge.Domain.Showcase;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Persistence.Seed;

/// <summary>
/// Seeds the public "Sản phẩm sinh viên" showcase catalog (completed student products
/// offered for demo / licensing / collaboration). Idempotent by slug.
/// </summary>
public static class ShowcaseSeed
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed record Member(string Name, string Role, string ClassName);
    private sealed record Metric(string Label, string Value);
    private sealed record SpecItem(string Name, string Value);
    private sealed record SpecGroup(string Category, List<SpecItem> Items);

    private sealed record ProductSeed(
        string Slug,
        string CreatedAt,
        StudentProduct.Content Content);

    private static string J(object value) => JsonSerializer.Serialize(value, JsonOptions);

    public static async Task SeedAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        var seeds = Seeds();
        var existing = await dbContext.StudentProducts
            .ToDictionaryAsync(product => product.Slug, cancellationToken);

        foreach (var seed in seeds)
        {
            if (existing.TryGetValue(seed.Slug, out var product))
            {
                product.Update(seed.Content);
            }
            else
            {
                product = new StudentProduct(seed.Slug, seed.Content);
                product.CreatedAt = DateTimeOffset.Parse(seed.CreatedAt);
                dbContext.StudentProducts.Add(product);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static List<ProductSeed> Seeds() => new()
    {
        new ProductSeed(
            "smartwms-quan-ly-kho-thong-minh",
            "2026-01-12",
            new StudentProduct.Content(
                Title: "SmartWMS — Hệ thống quản lý kho thông minh",
                Summary: "Hệ thống quản lý kho realtime với quét QR, định vị pallet và dự báo nhập hàng bằng machine learning, triển khai thử nghiệm tại kho thực phẩm C.P. Vietnam.",
                Category: "Web & Ứng dụng",
                AuthorType: StudentProductAuthorType.TEAM,
                License: StudentProductLicense.PURCHASE,
                Status: StudentProductStatus.AVAILABLE,
                Rating: 4.9m,
                ReviewsCount: 3,
                InterestCount: 14,
                SortOrder: 1,
                TeamName: "Team CodeForge",
                Mentor: "ThS. Võ Văn Triệu",
                Course: "Đồ án tốt nghiệp — HK1/2025–2026",
                ClientCompany: "C.P. Group",
                ClientLogo: "/assets/partners/cp_group.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/smartwms",
                RepoUrl: "https://github.com/skillbridge-dntu/smartwms",
                Price: 45000000m,
                PriceNote: "Bao gồm source code, tài liệu vận hành và 1 tháng hỗ trợ triển khai",
                AccentKey: "warehouse",
                CoverImage: "/assets/projects/smart-wms-ml-2.jpg",
                Score: null,
                DescriptionJson: J(new[]
                {
                    "SmartWMS được phát triển từ bài toán quản lý kho của C.P. Group trong môn Đồ án tốt nghiệp. Hệ thống theo dõi toàn bộ vòng đời pallet — từ nhập kho, lưu trữ, xuất hàng đến kiểm kê — trên bản đồ kho 2D/3D trực quan, cập nhật realtime qua WebSocket.",
                    "Nhóm tích hợp camera quét QR trên điện thoại và máy quét công nghiệp, kết hợp mô hình dự báo nhu cầu nhập hàng ( Prophet + XGBoost ) để đề xuất kế hoạch nhập sớm 7 ngày, giúp giảm tình trạng hết hàng cục bộ.",
                    "Hệ thống đã chạy thử nghiệm 2 tháng trên một kho thực phẩm 3.200 m² với hơn 12.000 pallet lượt quét, được hội đồng nghiệm thu đánh giá 9.2/10 và doanh nghiệp tiếp nhận tài liệu bàn giao đầy đủ."
                }),
                TechStackJson: J(new[] { "Next.js", "NestJS", "SQL Server", "SignalR", "XGBoost", "Docker" }),
                MembersJson: J(new[]
                {
                    new Member("Nguyễn Minh Khoa", "Team Lead / Backend", "21IT1"),
                    new Member("Trần Thị Mỹ Duyên", "Frontend & UI/UX", "21IT3"),
                    new Member("Lê Hoàng Phú", "IoT & Tích hợp", "21IT2"),
                    new Member("Phạm Ngọc Trâm", "Data / ML", "21IT4")
                }),
                FeaturesJson: J(new[]
                {
                    "Bản đồ kho 2D/3D realtime, định vị pallet theo tọa độ kệ",
                    "Quét QR đa thiết bị (mobile + máy quét công nghiệp)",
                    "Dự báo nhu cầu nhập hàng 7 ngày với mô hình ML",
                    "Phân quyền chi tiết theo vai trò kho, kiểm toán nhật ký thao tác",
                    "Báo cáo tồn kho, vòng quay hàng, cảnh báo HSD tự động"
                }),
                OutcomesJson: J(new[]
                {
                    "Nghiệm thu 9.2/10 từ hội đồng khoa CNTT & doanh nghiệp",
                    "Giảm 38% thời gian kiểm kho thủ công tại kho thử nghiệm",
                    "Đạt giải Nhì hackathon DNTU Open Innovation 2025"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Giảm thời gian kiểm kho", "-38%"),
                    new Metric("Độ chính xác tồn kho", "99.2%"),
                    new Metric("Thời gian phản hồi", "<120ms")
                }),
                GalleryImagesJson: "[]",
                SpecsJson: "[]",
                DeliverablesJson: "[]")),

        new ProductSeed(
            "portpulse-giam-sat-container",
            "2025-06-20",
            new StudentProduct.Content(
                Title: "PortPulse — Dashboard giám sát container realtime",
                Summary: "Bảng điều khiển giám sát lô container tại cảng Đồng Nai: theo dõi vị trí, thời gian lưu bãi và cảnh báo quá hạn tính phí, trực quan hóa trên bản đồ bãi.",
                Category: "AI & Dữ liệu",
                AuthorType: StudentProductAuthorType.TEAM,
                License: StudentProductLicense.REQUEST,
                Status: StudentProductStatus.TRANSFERRED,
                Rating: 4.8m,
                ReviewsCount: 2,
                InterestCount: 9,
                SortOrder: 2,
                TeamName: "Team Dockline",
                Mentor: "TS. Nguyễn Thị Thu Hà",
                Course: "Đồ án chuyên ngành — HK2/2024–2025",
                ClientCompany: "Cảng Đồng Nai",
                ClientLogo: "/assets/partners/dongnai_port.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/portpulse",
                RepoUrl: null,
                Price: null,
                PriceNote: "Đã chuyển giao — nhận yêu cầu phát triển phiên bản mới",
                AccentKey: "port",
                CoverImage: "/assets/projects/smart-port-ocr-1.jpg",
                Score: null,
                DescriptionJson: J(new[]
                {
                    "PortPulse là sản phẩm được xây dựng từ bài toán số hóa bãi container của Cảng Đồng Nai. Hệ thống tổng hợp dữ liệu từ e-Manifest và cột cổng để trực quan hóa từng ô bãi, tự động tính thời gian lưu bãi và cảnh báo các container sắp vượt ngưỡng miễn phí.",
                    "Điểm nhấn kỹ thuật là module xử lý stream dữ liệu vào/ra với Kafka, kết hợp quy tắc nghiệp vụ linh hoạt cho từng loại container (dry, reefer, ISO tank) — đã được giảng viên bảo trợ và cán bộ vận hành cảng đánh giá trong đợt nghiệm thu giữa kỳ.",
                    "Sản phẩm đã chuyển giao bản quyền cho Cảng Đồng Nai và đang được vận hành như một công cụ hỗ trợ xếp dỡ nội bộ."
                }),
                TechStackJson: J(new[] { "React", "ASP.NET Core", "Kafka", "Redis", "PostGIS", "ECharts" }),
                MembersJson: J(new[]
                {
                    new Member("Đặng Gia Bảo", "Backend / Stream", "20IT2"),
                    new Member("Nguyễn Khánh Linh", "Frontend & Data Viz", "20IT5"),
                    new Member("Trương Quốc Huy", "QA & DevOps", "20IT1")
                }),
                FeaturesJson: J(new[]
                {
                    "Sơ đồ bãi container trực quan, tô màu theo trạng thái và HSD lưu bãi",
                    "Stream dữ liệu cổng vào/ra realtime qua Kafka",
                    "Cảnh báo tự động container quá hạn tính phí qua email/Zalo",
                    "Báo cáo doanh thu lưu bãi dự kiến theo tuần/tháng"
                }),
                OutcomesJson: J(new[]
                {
                    "Đã chuyển giao chính thức cho Cảng Đồng Nai (06/2025)",
                    "Giảm 60% thời điểm soát sót container quá hạn",
                    "Nhóm được mời demo tại ngày hội hợp tác doanh nghiệp DNTU"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Giảm soát sót quá hạn", "-60%"),
                    new Metric("Dữ liệu cập nhật", "Realtime"),
                    new Metric("Số ô bãi quản lý", "1.400+")
                }),
                GalleryImagesJson: "[]",
                SpecsJson: "[]",
                DeliverablesJson: "[]")),

        new ProductSeed(
            "agrisens-nong-nghiep-thong-minh",
            "2025-11-05",
            new StudentProduct.Content(
                Title: "AgriSens — Trạm giám sát & điều khiển nông nghiệp IoT",
                Summary: "Hệ thống trạm cảm biến IoT năng lượng mặt trời giám sát vi khí hậu, tự động điều tiết tưới tiêu thông minh theo thuật toán ngưỡng động và quản trị toàn diện qua ứng dụng di động Flutter.",
                Category: "IoT & Tự động hóa",
                AuthorType: StudentProductAuthorType.INDIVIDUAL,
                License: StudentProductLicense.PURCHASE,
                Status: StudentProductStatus.AVAILABLE,
                Rating: 4.9m,
                ReviewsCount: 6,
                InterestCount: 14,
                SortOrder: 3,
                TeamName: null,
                Mentor: "ThS. Trần Quốc Dũng (Trưởng Bộ môn Kỹ thuật Máy tính)",
                Course: "Đồ án môn Hệ thống nhúng & IoT — HK1/2025–2026",
                ClientCompany: "HTX Nông nghiệp Công nghệ cao Long Khánh",
                ClientLogo: "/assets/partners/cp_group.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/agrisens",
                RepoUrl: "https://github.com/skillbridge-dntu/agrisens-iot",
                Price: 18000000m,
                PriceNote: "Bàn giao trọn gói: Mã nguồn, bản vẽ mạch PCB Altium, 1 trạm kit mẫu hoàn chỉnh và 30 ngày hỗ trợ kỹ thuật tận nơi",
                AccentKey: "agri",
                CoverImage: "/assets/companies/greentech-smart-greenhouse.jpg",
                Score: "9.2/10 — Xếp loại Xuất sắc",
                DescriptionJson: J(new[]
                {
                    "AgriSens được nghiên cứu và chế tạo xuất phát từ thực tế canh tác cây ăn trái và nông sản tại vùng đất đỏ Long Khánh, Đồng Nai. Nông dân thường phải tưới nước theo cảm tính, dẫn đến lãng phí 25–40% nguồn nước ngầm và tăng nguy cơ ngập úng rễ trong mùa mưa.",
                    "Hệ sinh thái AgriSens bao gồm 3 thành phần cốt lõi: (1) Trạm phần cứng ngoài trời chuẩn kháng nước IP66 dùng vi điều khiển ESP32 và tấm pin năng lượng mặt trời 5W độc lập; (2) Hệ thống cảm biến đất điện dung thế hệ mới chống ăn mòn hóa học kết hợp cảm biến vi khí hậu DHT22; (3) Ứng dụng di động Flutter và Web Dashboard trung tâm kết nối realtime qua giao thức MQTT bảo mật TLS.",
                    "Sản phẩm đã trải qua 90 ngày thử nghiệm thực địa liên tục trên diện tích 500 m² vườn thanh long tại Hợp tác xã Nông nghiệp Công nghệ cao Long Khánh. Kết quả nghiệm thu thực tế cho thấy hệ thống giúp giảm 30% lượng nước tiêu thụ, duy trì độ ẩm đất ở dải tối ưu 60–70%, và cảnh báo kịp thời 4 đợt sốc nhiệt cho cây trồng."
                }),
                TechStackJson: J(new[] { "ESP32 / C++", "MQTT Broker", "Flutter / Dart", "Node.js", "InfluxDB TimeSeries", "Solar MPPT" }),
                MembersJson: J(new[]
                {
                    new Member("Võ Thanh Thảo", "Trưởng đồ án / Kỹ sư Phần cứng & Di động", "22IT3")
                }),
                FeaturesJson: J(new[]
                {
                    "Giám sát vi khí hậu đa thông số: Độ ẩm đất, nhiệt độ môi trường, độ ẩm không khí và cường độ ánh sáng theo thời gian thực",
                    "Thuật toán tưới tự động thông minh: Tự kích hoạt van điện từ khi đất khô và tự ngắt khi độ ẩm đạt ngưỡng tối ưu",
                    "Điều khiển thủ công từ xa qua ứng dụng di động Flutter chỉ bằng 1 chạm với độ trễ dưới 500ms",
                    "Hệ thống cảnh báo thời tiết bất thường (nắng gắt kéo dài, độ ẩm tụt sâu) qua Push Notification",
                    "Biểu đồ trực quan hóa dữ liệu lịch sử theo giờ/ngày/tuần và xuất báo cáo CSV phục vụ nghiên cứu",
                    "Cơ chế hoạt động độc lập không cần điện lưới nhờ pin sạc năng lượng mặt trời tích hợp bộ quản lý nguồn MPPT"
                }),
                OutcomesJson: J(new[]
                {
                    "Tiết kiệm 30% lượng nước tưới tiêu trong suốt 90 ngày chạy thử nghiệm liên tục tại Long Khánh",
                    "Giá thành sản xuất kit dưới 1,5 triệu đồng/trạm — thấp hơn 65% so với thiết bị nhập ngoại cùng công năng",
                    "Được Ban Giám đốc HTX Nông nghiệp Long Khánh đánh giá cao và ký biên bản đề xuất nhân rộng quy mô 10 hecta",
                    "Hội đồng khoa học Khoa CNTT DNTU chấm điểm 9.2/10 — Xếp loại đồ án Xuất sắc"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Tiết kiệm nước tưới", "-30%"),
                    new Metric("Chi phí chế tạo / trạm", "<1,5 tr"),
                    new Metric("Thời gian chạy thử", "90 ngày"),
                    new Metric("Độ sẵn sàng hệ thống", "99.8%")
                }),
                GalleryImagesJson: J(new[]
                {
                    "/assets/dntu-engineering.jpg",
                    "/assets/dntu-laboratory.jpg",
                    "/assets/dntu-students.jpg",
                    "/assets/dntu-computer-lab.jpg"
                }),
                SpecsJson: J(new[]
                {
                    new SpecGroup("Phần cứng & Năng lượng", new List<SpecItem>
                    {
                        new("Vi điều khiển trung tâm", "ESP32-WROOM-32D Dual-Core 240MHz, 520KB SRAM"),
                        new("Nguồn cấp độc lập", "Pin sạc Li-ion 18650 (3.7V 3000mAh) + Tấm pin Solar 5W"),
                        new("Thời lượng pin dự phòng", "Hoạt động liên tục 14 ngày khi trời mưa hoàn toàn không có nắng"),
                        new("Chuẩn vỏ bảo vệ", "Hộp kín IP66 chống nước, chống bụi, chống tia UV ngoài trời")
                    }),
                    new SpecGroup("Cảm biến & Đo lường", new List<SpecItem>
                    {
                        new("Cảm biến độ ẩm đất", "Capacitive Soil Moisture Sensor v1.2 (chống ăn mòn hóa học)"),
                        new("Cảm biến nhiệt - ẩm không khí", "DHT22 độ chính xác cao (sai số ±0.5°C, ±2% RH)"),
                        new("Cảm biến quang học", "Cảm biến quang trở LDR đo cường độ bức xạ ánh sáng mặt trời"),
                        new("Tần suất thu thập dữ liệu", "Chu kỳ quét 3 phút/lần, gửi dữ liệu lên Cloud mỗi 5 phút")
                    }),
                    new SpecGroup("Kết nối & Phần mềm", new List<SpecItem>
                    {
                        new("Giao thức truyền thông", "MQTT qua kết nối Wi-Fi 2.4GHz bảo mật TLS 1.3"),
                        new("Ứng dụng di động", "Flutter đa nền tảng (chạy mượt mà trên cả Android & iOS)"),
                        new("Cơ sở dữ liệu", "InfluxDB (chuyên dụng cho dữ liệu chuỗi thời gian Time-Series)"),
                        new("Cơ chế tưới thông minh", "Tự động kích hoạt van điện từ khi độ ẩm đất dưới ngưỡng cài đặt")
                    })
                }),
                DeliverablesJson: J(new[]
                {
                    "Toàn bộ mã nguồn Firmware ESP32 (C/C++ PlatformIO) và Ứng dụng di động Flutter (iOS/Android)",
                    "File thiết kế sơ đồ nguyên lý và layout mạch in PCB hai lớp (Altium Designer)",
                    "01 Bộ trạm cảm biến AgriSens phần cứng hoàn chỉnh (kèm pin Li-ion 18650 và tấm pin năng lượng mặt trời 5W)",
                    "Tài liệu hướng dẫn lắp đặt, vận hành và tài liệu API kết nối MQTT chi tiết (PDF)",
                    "Biên bản nghiệm thu đề tài chính quy có xác nhận của Khoa CNTT Trường ĐH Công nghệ Đồng Nai",
                    "30 ngày đồng hành kỹ thuật, hỗ trợ cấu hình và lắp đặt thực tế tại trang trại"
                }))),

        new ProductSeed(
            "fintrack-dong-tien-sme",
            "2025-04-18",
            new StudentProduct.Content(
                Title: "FinTrack — Quản lý dòng tiền cho doanh nghiệp nhỏ",
                Summary: "Ứng dụng web giúp doanh nghiệp nhỏ ghi nhận thu – chi, quét hóa đơn bằng OCR và nhận cảnh báo dòng tiền trước 30 ngày dựa trên lịch sử giao dịch.",
                Category: "Web & Ứng dụng",
                AuthorType: StudentProductAuthorType.INDIVIDUAL,
                License: StudentProductLicense.OPEN,
                Status: StudentProductStatus.AVAILABLE,
                Rating: 4.5m,
                ReviewsCount: 1,
                InterestCount: 4,
                SortOrder: 4,
                TeamName: null,
                Mentor: "ThS. Lâm Tửng Quang",
                Course: "Đồ án môn Lập trình web nâng cao — HK2/2024–2025",
                ClientCompany: "Bài toán mở — hướng đến SME Đồng Nai",
                ClientLogo: "/assets/partners/bidv.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/fintrack",
                RepoUrl: "https://github.com/skillbridge-dntu/fintrack",
                Price: null,
                PriceNote: "Nguồn mở MIT — doanh nghiệp có thể tự triển khai hoặc mời tác giả hợp tác",
                AccentKey: "fintech",
                CoverImage: "/assets/projects/fintech-fraud-ai-1.jpg",
                Score: null,
                DescriptionJson: J(new[]
                {
                    "FinTrack được phát triển cá nhân trong môn Lập trình web nâng cao, hướng đến các doanh nghiệp nhỏ chưa có kế toán chuyên trách. Ứng dụng cho phép nhập thu chi thủ công hoặc chụp ảnh hóa đơn để OCR tự điền thông tin.",
                    "Điểm nhấn là module dự báo dòng tiền 30 ngày tới dựa trên chu kỳ thanh toán lịch sử, giúp chủ doanh nghiệp biết trước các thời điểm căng tiền và chủ động điều chỉnh.",
                    "Sản phẩm có bản demo online với dữ liệu mẫu hoàn chỉnh, phù hợp làm nền tảng để xây dựng sản phẩm tài chính nội bộ của doanh nghiệp."
                }),
                TechStackJson: J(new[] { "React", "TypeScript", "ASP.NET Core", "SQL Server", "Tesseract OCR" }),
                MembersJson: J(new[]
                {
                    new Member("Huỳnh Nhất Tín", "Fullstack Developer", "21IT6")
                }),
                FeaturesJson: J(new[]
                {
                    "Ghi nhận thu – chi theo danh mục, ví và dự án",
                    "OCR hóa đơn tự điền số tiền, ngày, nhà cung cấp",
                    "Dự báo dòng tiền 30 ngày và cảnh báo thời điểm căng tiền",
                    "Xuất báo cáo tháng phục vụ làm việc với ngân hàng"
                }),
                OutcomesJson: J(new[]
                {
                    "Chấm điểm A+ đồ án môn học, bảo vệ demo trực tiếp",
                    "Demo online vận hành ổn định với dữ liệu mẫu 12 tháng",
                    "Được 4 doanh nghiệp nhỏ đặt lịch tư vấn triển khai nội bộ"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Điểm đồ án", "A+"),
                    new Metric("Độ chính xác OCR", "92%"),
                    new Metric("Thời gian ghi nhận/hóa đơn", "<8 giây")
                }),
                GalleryImagesJson: "[]",
                SpecsJson: "[]",
                DeliverablesJson: "[]")),

        new ProductSeed(
            "eduquest-hoc-tap-gamification",
            "2025-12-15",
            new StudentProduct.Content(
                Title: "EduQuest — Nền tảng học tập gamification cho lớp CNTT",
                Summary: "Nền tảng quiz và thử thách code theo tuần với bảng xếp hạng lớp học, huy hiệu động lực, được giảng viên khoa CNTT dùng thử cho 2 lớp học phần.",
                Category: "Web & Ứng dụng",
                AuthorType: StudentProductAuthorType.TEAM,
                License: StudentProductLicense.OPEN,
                Status: StudentProductStatus.SHOWCASE,
                Rating: 4.6m,
                ReviewsCount: 2,
                InterestCount: 5,
                SortOrder: 5,
                TeamName: "Team ByteQuest",
                Mentor: "ThS. Nguyễn Thị Kim Tuyến",
                Course: "Đồ án môn Công nghệ phần mềm — HK1/2025–2026",
                ClientCompany: "Khoa CNTT DNTU (dùng thử nội bộ)",
                ClientLogo: "/assets/partners/dntu_forge.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/eduquest",
                RepoUrl: "https://github.com/skillbridge-dntu/eduquest",
                Price: null,
                PriceNote: "Nguồn mở cho giáo dục — nhận yêu cầu tùy biến cho đơn vị khác",
                AccentKey: "education",
                CoverImage: "/assets/dntu-computer-lab.jpg",
                Score: null,
                DescriptionJson: J(new[]
                {
                    "EduQuest được xây dựng bởi nhóm 3 sinh viên từ môn Công nghệ phần mềm, nhằm tăng động lực tự học cho sinh viên thông qua cơ chế game: nhiệm vụ tuần, huy hiệu, chuỗi ngày học liên tiếp và bảng xếp hạng lớp.",
                    "Giảng viên tạo bộ đề theo từng học phần, hệ thống tự chấm phần tự luận ngắn bằng so khớp từ khóa và AI, thống kê câu hỏi học sinh hay sai để giảng viên điều chỉnh bài giảng.",
                    "Nền tảng đã được dùng thử với 2 lớp học phần (~90 sinh viên) trong một học kỳ và có bản nguồn mở cho trường bạn tham khảo."
                }),
                TechStackJson: J(new[] { "Next.js", "Firebase", "Tailwind CSS", "OpenAI API" }),
                MembersJson: J(new[]
                {
                    new Member("Nguyễn Phạm Anh Thư", "Product & Frontend", "22IT1"),
                    new Member("Lý Gia Hân", "Frontend", "22IT2"),
                    new Member("Trần Nhật Nam", "Backend", "22IT4")
                }),
                FeaturesJson: J(new[]
                {
                    "Nhiệm vụ tuần, huy hiệu, chuỗi ngày học và bảng xếp hạng lớp",
                    "Soạn đề trực tuyến với ngân hàng câu hỏi dùng chung",
                    "Chấm tự luận ngắn bằng AI kết hợp từ khóa",
                    "Dashboard giảng viên: câu hỏi hay sai, tiến độ từng sinh viên"
                }),
                OutcomesJson: J(new[]
                {
                    "Tỷ lệ hoàn thành quiz tăng từ 54% lên 81% sau 1 học kỳ dùng thử",
                    "Được khoa CNTT giữ lại làm công cụ hỗ trợ dạy học",
                    "Chuyển đổi nguồn mở cho các trường trong cụm hợp tác"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Tỷ lệ hoàn thành quiz", "81%"),
                    new Metric("Sinh viên dùng thử", "90+"),
                    new Metric("Câu hỏi trong ngân hàng", "1.200+")
                }),
                GalleryImagesJson: "[]",
                SpecsJson: "[]",
                DeliverablesJson: "[]")),

        new ProductSeed(
            "medibook-dat-lich-kham",
            "2025-07-02",
            new StudentProduct.Content(
                Title: "MediBook — Hệ thống đặt lịch khám phòng bệnh",
                Summary: "Hệ thống đặt lịch khám trực tuyến cho phòng bệnh tư: chọn bác sĩ, khung giờ trống, nhận phiếu khám QR và nhắc lịch tự động qua ZNS.",
                Category: "Web & Ứng dụng",
                AuthorType: StudentProductAuthorType.TEAM,
                License: StudentProductLicense.PURCHASE,
                Status: StudentProductStatus.AVAILABLE,
                Rating: 4.8m,
                ReviewsCount: 2,
                InterestCount: 7,
                SortOrder: 6,
                TeamName: "Team CarePlus DNTU",
                Mentor: "TS. Phạm Văn Đức",
                Course: "Đồ án tốt nghiệp — HK2/2024–2025",
                ClientCompany: "Phòng khám đa khoa Hòa Bình (Biên Hòa)",
                ClientLogo: "/assets/partners/hdbank.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/medibook",
                RepoUrl: null,
                Price: 32000000m,
                PriceNote: "Bản quyền cho 1 cơ sở; hỗ trợ cài đặt & đào tạo nhân viên",
                AccentKey: "health",
                CoverImage: "/assets/projects/telemedicine-1.jpg",
                Score: null,
                DescriptionJson: J(new[]
                {
                    "MediBook là đồ án tốt nghiệp của nhóm 4 sinh viên, phát triển từ nhu cầu thực tế của một phòng khám đa khoa tại TP. Biên Hòa — nơi bệnh nhân phải xếp hàng gọi điện đặt lịch vào giờ cao điểm.",
                    "Hệ thống quản lý lịch làm việc từng bác sĩ, chặn trùng giờ tự động, phát phiếu khám QR để check-in tại quầy và gửi nhắc lịch qua Zalo ZNS (tích hợp sẵn, có cấu hình test mode cho demo).",
                    "Phần quản trị cho phòng khám thống kê lượng bệnh nhân theo bác sĩ, theo khung giờ để sắp xếp nhân sự hợp lý hơn."
                }),
                TechStackJson: J(new[] { "Vue 3", "Laravel", "MySQL", "ZNS API", "Docker" }),
                MembersJson: J(new[]
                {
                    new Member("Bùi Tấn Phát", "Team Lead / Backend", "20IT3"),
                    new Member("Đỗ Thị Tuyết Ngân", "Frontend", "20IT5"),
                    new Member("Nguyễn Hoàng Duy", "Backend & Tích hợp ZNS", "20IT2"),
                    new Member("Châu Ngọc Diệp", "QA & Tài liệu", "20IT6")
                }),
                FeaturesJson: J(new[]
                {
                    "Đặt lịch theo bác sĩ, khung giờ trống realtime, chặn trùng giờ",
                    "Phiếu khám QR check-in tại quầy, giảm thời gian chờ",
                    "Nhắc lịch tự động qua Zalo ZNS cho bệnh nhân",
                    "Thống kê lượt khám theo bác sĩ / khung giờ / ngày"
                }),
                OutcomesJson: J(new[]
                {
                    "Nghiệm thu loại Giỏi, phòng khám dùng thử 6 tuần",
                    "Giảm 45% cuộc gọi đặt lịch vào giờ cao điểm",
                    "Tài liệu bàn giao: sơ đồ nghiệp vụ, API docs, hướng dẫn vận hành"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Giảm cuộc gọi đặt lịch", "-45%"),
                    new Metric("Thời gian check-in", "<30 giây"),
                    new Metric("Lịch nhắc đúng hẹn", "88%")
                }),
                GalleryImagesJson: "[]",
                SpecsJson: "[]",
                DeliverablesJson: "[]")),

        new ProductSeed(
            "hirebot-chatbot-tuyen-dung",
            "2025-05-22",
            new StudentProduct.Content(
                Title: "HireBot — Chatbot sàng lọc ứng viên AI",
                Summary: "Chatbot AI trò chuyện với ứng viên trên fanpage, đặt câu hỏi theo mẫu tuyển dụng, chấm điểm CV và chuyển ứng viên phù hợp vào danh sách phỏng vấn.",
                Category: "AI & Dữ liệu",
                AuthorType: StudentProductAuthorType.INDIVIDUAL,
                License: StudentProductLicense.REQUEST,
                Status: StudentProductStatus.SHOWCASE,
                Rating: 4.4m,
                ReviewsCount: 1,
                InterestCount: 8,
                SortOrder: 7,
                TeamName: null,
                Mentor: "TS. Trần Thị Ngọc Lan",
                Course: "Đồ án môn Trí tuệ nhân tạo ứng dụng — HK2/2024–2025",
                ClientCompany: "Bài toán mở — hướng đến nhà tuyển dụng CNTT",
                ClientLogo: "/assets/partners/fpt.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/hirebot",
                RepoUrl: null,
                Price: null,
                PriceNote: "Nhận yêu cầu hợp tác phát triển tiếp / nghiên cứu sinh viên theo đề tài",
                AccentKey: "ai",
                CoverImage: "/assets/projects/ai-chatbot-crm-2.jpg",
                Score: null,
                DescriptionJson: J(new[]
                {
                    "HireBot là đồ án cá nhân của sinh viên năm 3, thuộc môn Trí tuệ nhân tạo ứng dụng. Chatbot được nhúng vào fanpage Facebook và website doanh nghiệp, tự động trả lời thắc mắc vị trí tuyển dụng và sàng lọc ứng viên theo bộ câu hỏi mẫu.",
                    "Phần chấm điểm kết hợp embedding CV với mô tả vị trí (cosine similarity) và quy tắc nghiệp vụ của nhà tuyển dụng; kết quả hiển thị bảng xếp hạng ứng viên kèm lý do chấm điểm để HR duyệt.",
                    "Sản phẩm hoàn thiện ở mức demo tốt — phù hợp làm MVP để doanh nghiệp nhân rộng thêm kịch bản tuyển dụng riêng."
                }),
                TechStackJson: J(new[] { "Python", "FastAPI", "LangChain", "OpenAI API", "PostgreSQL" }),
                MembersJson: J(new[]
                {
                    new Member("Lâm Vĩnh Khang", "AI Developer", "22IT5")
                }),
                FeaturesJson: J(new[]
                {
                    "Chatbot sàng lọc trên fanpage & website, trả lời FAQ tuyển dụng",
                    "Chấm điểm CV bằng embedding + quy tắc nghiệp vụ của doanh nghiệp",
                    "Bảng xếp hạng ứng viên kèm lý do chấm điểm cho HR duyệt",
                    "Dashboard quản trị kịch bản hội thoại theo vị trí"
                }),
                OutcomesJson: J(new[]
                {
                    "Bảo vệ điểm 9/10, demo hội thoại thật với 30 CV mẫu",
                    "Rút ngắn thời gian sàng lọc CV từ ~45 phút còn ~5 phút/chợt vị trí",
                    "Có kịch bản mẫu cho 3 vị trí: BE, FE, QA"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Thời gian sàng lọc/vị trí", "-85%"),
                    new Metric("Độ chính xác đề xuất", "87%"),
                    new Metric("CV demo đã chấm", "30")
                }),
                GalleryImagesJson: "[]",
                SpecsJson: "[]",
                DeliverablesJson: "[]")),

        new ProductSeed(
            "saferoute-canh-bao-giao-thong",
            "2025-08-30",
            new StudentProduct.Content(
                Title: "SafeRoute — Cảnh báo điểm đen tai nạn giao thông",
                Summary: "Ứng dụng mobile cộng dữ liệu điểm đen tai nạn trên QL1A và đường tỉnh Đồng Nai, cảnh báo khi lái xe tiến gần và đề xuất đường đi an toàn hơn.",
                Category: "Mobile",
                AuthorType: StudentProductAuthorType.TEAM,
                License: StudentProductLicense.REQUEST,
                Status: StudentProductStatus.SHOWCASE,
                Rating: 4.5m,
                ReviewsCount: 1,
                InterestCount: 3,
                SortOrder: 8,
                TeamName: "Team SafeDrive",
                Mentor: "ThS. Huỳnh Trung Tín",
                Course: "Đồ án môn Ứng dụng di động — HK2/2024–2025",
                ClientCompany: "Bài toán mở — dữ liệu Cục Đường bộ Việt Nam",
                ClientLogo: "/assets/partners/vnpt.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/saferoute",
                RepoUrl: null,
                Price: null,
                PriceNote: "Mời doanh nghiệp đồng tài trợ phát triển bản thương mại hóa",
                AccentKey: "traffic",
                CoverImage: "/assets/projects/smart-port-ocr-2.jpg",
                Score: null,
                DescriptionJson: J(new[]
                {
                    "SafeRoute là đồ án nhóm thuộc môn Ứng dụng di động, tận dụng dữ liệu tai nạn công khai từ Cục Đường bộ VN để xây dựng bản đồ điểm đen cho khu vực Đồng Nai.",
                    "Ứng dụng mobile (Flutter) cảnh báo bằng giọng nói và popup khi xe tiến vào bán kính 500m quanh điểm đen, đồng thời học hành vi lái (gia tốc gắt, vượt tốc) để gợi ý tuyến đường an toàn hơn cho người dùng thường xuyên đi lại.",
                    "Nhóm xây dựng cả website quản trị cho đơn vị quản lý đường bộ cập nhật dữ liệu điểm đen mới."
                }),
                TechStackJson: J(new[] { "Flutter", "Node.js", "MongoDB", "Google Maps API", "WebSockets" }),
                MembersJson: J(new[]
                {
                    new Member("Nguyễn Trọng Nhân", "Mobile Lead", "21IT4"),
                    new Member("Trần Mai Lan", "Backend", "21IT2"),
                    new Member("Phan Thanh Lộc", "Data & Maps", "21IT1")
                }),
                FeaturesJson: J(new[]
                {
                    "Bản đồ điểm đen tai nạn khu vực Đồng Nai, cập nhật theo quý",
                    "Cảnh báo giọng nói + popup khi tiến gần điểm đen (500m)",
                    "Gợi ý tuyến đường an toàn dựa trên lịch sử di chuyển",
                    "Website quản trị cập nhật điểm đen cho đơn vị quản lý"
                }),
                OutcomesJson: J(new[]
                {
                    "Đạt giải Ba cuộc thi sinh viên nghiên cứu khoa học EuREKA khu vực",
                    "Số hóa 214 điểm đen trên địa bàn Đồng Nai",
                    "Demo ổn định trên Android/iOS với dữ liệu GPS thật"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Điểm đen đã số hóa", "214"),
                    new Metric("Độ trễ cảnh báo", "<1 giây"),
                    new Metric("Giải thưởng", "EuREKA Ba")
                }),
                GalleryImagesJson: "[]",
                SpecsJson: "[]",
                DeliverablesJson: "[]")),

        new ProductSeed(
            "retaillens-phan-tich-khach-hang",
            "2026-02-10",
            new StudentProduct.Content(
                Title: "RetailLens — Phân tích hành vi khách hàng tại cửa hàng",
                Summary: "Hệ thống camera + AI đếm dòng người, phân tích vùng chú ý tại cửa hàng bán lẻ, giúp chủ cửa hàng sắp xếp kệ hàng và nhân sự theo giờ cao điểm.",
                Category: "AI & Dữ liệu",
                AuthorType: StudentProductAuthorType.TEAM,
                License: StudentProductLicense.PURCHASE,
                Status: StudentProductStatus.AVAILABLE,
                Rating: 4.9m,
                ReviewsCount: 2,
                InterestCount: 11,
                SortOrder: 9,
                TeamName: "Team VisionLab",
                Mentor: "TS. Lê Thị Bích Thuận",
                Course: "Đồ án tốt nghiệp — HK1/2025–2026",
                ClientCompany: "Chuỗi cửa hàng tiện lợi SaigonCo.op (Biên Hòa)",
                ClientLogo: "/assets/partners/cp_group.svg",
                DemoVideoUrl: "https://www.youtube.com/embed/aqz-KE-bpKQ",
                DemoUrl: "https://demo.skillbridge.dntu.edu.vn/retaillens",
                RepoUrl: null,
                Price: 58000000m,
                PriceNote: "Theo số camera; giá đã gồm cấu hình mô hình cho mặt bằng của bạn",
                AccentKey: "retail",
                CoverImage: "/assets/projects/smart-retail-pos-1.jpg",
                Score: null,
                DescriptionJson: J(new[]
                {
                    "RetailLens phát triển từ bài toán tối ưu mặt bằng của một chuỗi cửa hàng tiện lợi tại Biên Hòa. Hệ thống dùng camera hiện có kết hợp mô hình YOLOv8 để đếm dòng người vào từng khu vực, đo thời gian dừng tại kệ (dwell time) mà không lưu hình ảnh khuôn mặt — tôn trọng quyền riêng tư.",
                    "Dashboard tổng hợp nhiệt độ chú ý (heatmap), tỷ lệ chuyển đổi theo khu vực và giờ cao điểm, đề xuất sắp xếp kệ hàng và ca nhân sự phù hợp.",
                    "Sản phẩm đã demo tại cửa hàng thật với 2 camera trong 4 tuần và báo cáo nghiệm thu đầy đủ."
                }),
                TechStackJson: J(new[] { "Python", "YOLOv8", "FastAPI", "React", "ClickHouse" }),
                MembersJson: J(new[]
                {
                    new Member("Đỗ Nhật Hào", "Computer Vision", "20IT1"),
                    new Member("Nguyễn Yến Nhi", "Dashboard & BI", "20IT4"),
                    new Member("Vũ Minh Quân", "Backend & Triển khai", "20IT3")
                }),
                FeaturesJson: J(new[]
                {
                    "Đếm dòng người theo khu vực, đo dwell time tại kệ hàng",
                    "Heatmap vùng chú ý, không lưu hình ảnh khuôn mặt",
                    "Tỷ lệ chuyển đổi theo khu vực và khung giờ",
                    "Đề xuất sắp xếp kệ + ca nhân sự theo dữ liệu thực tế"
                }),
                OutcomesJson: J(new[]
                {
                    "Tăng 12% tỷ lệ chuyển đổi tại khu vực được sắp xếp lại theo heatmap",
                    "Bảo mật theo thiết kế: chỉ lưu metadata, không lưu hình ảnh nhận dạng",
                    "Nhận lời tiếp nhận thương mại hóa từ 2 chuỗi bán lẻ"
                }),
                MetricsJson: J(new[]
                {
                    new Metric("Tăng tỷ lệ chuyển đổi", "+12%"),
                    new Metric("Độ chính xác đếm", "94%"),
                    new Metric("Camera demo", "2 cửa hàng")
                }),
                GalleryImagesJson: "[]",
                SpecsJson: "[]",
                DeliverablesJson: "[]"))
    };
}
