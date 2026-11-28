# Jiexiang SkyBattle 3D

Game không chiến arcade 3D góc nhìn thứ ba cho macOS và Windows, phát triển bằng Godot .NET và C#. Người chơi có thể tập bay trên Archipelago Frontier hoặc vào trận Domination, Endless Airspace và Elimination.

## Thành phần

| Thư mục | Vai trò |
| --- | --- |
| `scenes/`, `scripts/`, `assets/` | Client Godot, mô phỏng bay và chiến đấu, Dedicated Server, mô hình và hiệu ứng |
| `backend/SkyBattle3D.Api/` | API ASP.NET Core cho hồ sơ phi công, quyền sở hữu máy bay, cấu hình và kết quả |
| `frontend/admin/` | Giao diện quản trị React và Vite |

## Chạy thử game

Mở `project.godot` bằng **Godot 4.7.2 .NET** và dùng .NET SDK có hỗ trợ **net8.0**. Mở `scenes/modes/TrainingScene.tscn` rồi nhấn **F6** để thử Huấn luyện Offline trong editor. Backend dùng **.NET 10** và frontend Admin dùng **Node.js**.

Di chuột để lái, **W/S** để đổi ga, **Shift** để tăng tốc, **chuột trái** để dùng vũ khí chính và **chuột phải** để phóng tên lửa khi đã khóa mục tiêu. Ở các mẫu có laser, giữ chuột trái để nạp và bắn.

## Kiến trúc

[Tài liệu kiến trúc và luồng tương tác](SkyBattle-3D-Kien-truc-he-thong.docx) mô tả cách client, Admin, API, Dedicated Server và cơ sở dữ liệu phối hợp khi chạy local và online.
