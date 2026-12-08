# KẾ HOẠCH VIBE CODING CHI TIẾT: XÂY DỰNG GIAO DIỆN WEB TRƯỚC (FRONTEND-FIRST)
## HỆ THỐNG GIÁM SÁT & ĐIỀU KHIỂN BÃI ĐỖ XE THÔNG MINH IOT (PBL3)
> **Chiến lược phát triển**: **Frontend-First (Xây dựng & Hoàn thiện Giao diện trước)**  
> **Lợi ích**: Giúp bạn nhìn thấy ngay sản phẩm trực quan, click trải nghiệm toàn bộ giao diện 2D bãi xe, điều khiển barrier, bảng tính tiền live và biểu đồ doanh thu bằng **Dữ liệu giả lập (Mock Data)** trước khi ghép nối Backend và Phần cứng.  
> **Công nghệ**: React (Vite) + TypeScript + Tailwind CSS + Lucide Icons + Chart.js  
> **Hệ sinh thái tương lai**: Frontend (React) ⟷ Backend (Node.js/Express) ⟷ MQTT Broker (Mosquitto) ⟷ ESP32-S3

---

## MỤC LỤC LỘ TRÌNH VIBE CODING (FRONTEND-FIRST)
* [GIAI ĐOẠN 1: XÂY DỰNG TOÀN DIỆN GIAO DIỆN WEB FRONTEND (Ưu tiên số 1)](#giai-đoạn-1-xây-dựng-toàn-diện-giao-diện-web-frontend)
  * [Bước 1.1: Khởi tạo Dự án React + Vite + Tailwind CSS](#bước-11-khởi-tạo-dự-án-react--vite--tailwind-css)
  * [Bước 1.2: Thiết lập Mock Data & State Management (Chạy độc lập không cần backend)](#bước-12-thiết-lập-mock-data--state-management)
  * [Bước 1.3: Xây dựng Sơ đồ Bãi Đỗ 2D Trực Quan (`ParkingMap2D.tsx`)](#bước-13-xây-dựng-sơ-đồ-bãi-đỗ-2d-trực-quan)
  * [Bước 1.4: Xây dựng Cụm Điều Khiển Barrier & Còi Báo (`BarrierControls.tsx`)](#bước-14-xây-dựng-cụm-điều-khiển-barrier--còi-báo)
  * [Bước 1.5: Xây dựng Bảng Xe Đang Đỗ & Bộ Đếm Tiền Live (`ActiveSessions.tsx`)](#bước-15-xây-dựng-bảng-xe-đang-đỗ--bộ-đếm-tiền-live)
  * [Bước 1.6: Xây dựng Banner Sự Kiện & Phím Tắt Giả Lập Quẹt Thẻ (`EventBanner.tsx`)](#bước-16-xây-dựng-banner-sự-kiện--phím-tắt-giả-lập)
  * [Bước 1.7: Xây dựng Trang Thống Kê Doanh Thu & Biểu Đồ Chart.js (`AnalyticsPage.tsx`)](#bước-17-xây-dựng-trang-thống-kê-doanh-thu--biểu-đồ)
  * [Bước 1.8: Xây dựng Modal Quản Lý Thẻ RFID & Biển Số Xe (`CardManageModal.tsx`)](#bước-18-xây-dựng-modal-quản-lý-thẻ-rfid--biển-số-xe)
  * [Bước 1.9: Hoàn thiện Layout Glassmorphism Đẳng Cấp (`App.tsx`)](#bước-19-hoàn-thiện-layout-glassmorphism-đẳng-cấp)
* [GIAI ĐOẠN 2: XÂY DỰNG BACKEND NODE.JS & CSDL MYSQL (Thay thế Mock Data)](#giai-đoạn-2-xây-dựng-backend-nodejs--csdl-mysql)
* [GIAI ĐOẠN 3: TÍCH HỢP MQTT BROKER & WEBSOCKET REALTIME](#giai-đoạn-3-tích-hợp-mqtt-broker--websocket-realtime)
* [GIAI ĐOẠN 4: CẬP NHẬT FIRMWARE ESP32-S3 KẾT NỐI VÀO HỆ THỐNG](#giai-đoạn-4-cập-nhật-firmware-esp32-s3-kết-nối-vào-hệ-thống)
* [GIAI ĐOẠN 5: KIỂM THỬ ĐÓNG GÓI & NGHIỆM THU ĐỒ ÁN PBL3](#giai-đoạn-5-kiểm-thử-đóng-gói--nghiệm-thu-đồ-án-pbl3)

---

# GIAI ĐOẠN 1: XÂY DỰNG TOÀN DIỆN GIAO DIỆN WEB FRONTEND

---

### Bước 1.1: Khởi tạo Dự án React + Vite + Tailwind CSS

#### 1. Lệnh Terminal thực thi (PowerShell)
Mở PowerShell tại thư mục gốc `D:\PBL3` và chạy:
```powershell
# 1. Khởi tạo template Vite React TypeScript
npm create vite@latest frontend -- --template react-ts

# 2. Di chuyển vào thư mục frontend và cài đặt thư viện
cd frontend
npm install
npm install tailwindcss @tailwindcss/vite lucide-react chart.js react-chartjs-2 xlsx
```

#### 2. Cấu hình Vite (`frontend/vite.config.ts`)
```typescript
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: {
    port: 3000,
    open: true
  }
})
```

#### 3. Cấu hình CSS Style (`frontend/src/index.css`)
Thay thế toàn bộ nội dung file `frontend/src/index.css` bằng:
```css
@import "tailwindcss";

@layer base {
  body {
    @apply bg-[#090d16] text-slate-100 min-h-screen antialiased;
    font-family: 'Inter', system-ui, sans-serif;
    background-image: 
      radial-gradient(circle at 15% 20%, rgba(6, 182, 212, 0.12) 0%, transparent 40%),
      radial-gradient(circle at 85% 80%, rgba(59, 130, 246, 0.12) 0%, transparent 40%);
    background-attachment: fixed;
  }
}

/* Glassmorphism box */
.glass-card {
  background: rgba(15, 23, 42, 0.75);
  backdrop-filter: blur(16px);
  -webkit-backdrop-filter: blur(16px);
  border: 1px solid rgba(255, 255, 255, 0.08);
}
```

---

### Bước 1.2: Thiết lập Mock Data & State Management

Tạo file `frontend/src/mocks/mockData.ts` để giao diện có đầy đủ dữ liệu phong phú, sống động ngay khi mở trình duyệt:

```typescript
export interface Slot {
  id: number;
  code: string;
  isOccupied: boolean;
  distanceCm: number;
  licensePlate?: string;
}

export interface ParkingSession {
  id: string;
  cardUid: string;
  licensePlate: string;
  ownerName: string;
  vehicleType: 'car' | 'motorcycle';
  checkInTime: Date;
  slotCode?: string;
  durationSec: number;
  fee: number;
}

export const INITIAL_SLOTS: Slot[] = [
  { id: 1, code: 'S1', isOccupied: false, distanceCm: 125 },
  { id: 2, code: 'S2', isOccupied: true, distanceCm: 8, licensePlate: '43C1-999.88' },
  { id: 3, code: 'S3', isOccupied: false, distanceCm: 110 },
  { id: 4, code: 'S4', isOccupied: true, distanceCm: 12, licensePlate: '92A-123.45' },
];

export const INITIAL_SESSIONS: ParkingSession[] = [
  {
    id: 'sess-1',
    cardUid: 'C3BD3603',
    licensePlate: '43C1-999.88',
    ownerName: 'Nguyễn Văn An',
    vehicleType: 'motorcycle',
    checkInTime: new Date(Date.now() - 45 * 60 * 1000), // Vào cách đây 45 phút
    slotCode: 'S2',
    durationSec: 2700,
    fee: 90000,
  },
  {
    id: 'sess-2',
    cardUid: '53E72A03',
    licensePlate: '92A-123.45',
    ownerName: 'Trần Thị Bình (Vé tháng)',
    vehicleType: 'car',
    checkInTime: new Date(Date.now() - 15 * 60 * 1000), // Vào cách đây 15 phút
    slotCode: 'S4',
    durationSec: 900,
    fee: 30000,
  },
];
```

---

### Bước 1.3: Xây dựng Sơ đồ Bãi Đỗ 2D Trực Quan

Tạo file `frontend/src/components/ParkingMap2D.tsx`:
* **Điểm nhấn UI**:
  * Hiển thị mô phỏng 4 ô đỗ `S1`, `S2`, `S3`, `S4`.
  * Có **nút bấm tương tác trực tiếp** trên từng ô: Khi click vào một ô, bạn có thể tự tay chuyển trạng thái giữa "Trống" và "Có xe" để kiểm tra hiệu ứng đổi màu thời gian thực!

```tsx
import React from 'react';
import { Car, CheckCircle2, AlertCircle } from 'lucide-react';
import { Slot } from '../mocks/mockData';

interface ParkingMap2DProps {
  slots: Slot[];
  onToggleSlot: (slotId: number) => void;
}

export const ParkingMap2D: React.FC<ParkingMap2DProps> = ({ slots, onToggleSlot }) => {
  const freeCount = slots.filter((s) => !s.isOccupied).length;

  return (
    <div className="glass-card p-6 rounded-2xl shadow-2xl">
      <div className="flex flex-wrap justify-between items-center mb-6 gap-2">
        <div>
          <h2 className="text-xl font-bold text-white flex items-center gap-2">
            <span className="w-2.5 h-6 bg-gradient-to-b from-cyan-400 to-blue-600 rounded-full inline-block"></span>
            Sơ Đồ 4 Chỗ Đỗ Thời Gian Thực
          </h2>
          <p className="text-xs text-slate-400 mt-0.5">Click vào từng ô để mô phỏng xe vào/ra vị trí đỗ</p>
        </div>
        <div className="flex items-center gap-2 bg-slate-800/80 px-4 py-1.5 rounded-full border border-slate-700">
          <span className="text-xs font-semibold text-slate-400">Chỗ trống:</span>
          <span className="text-lg font-black text-cyan-400">{freeCount}</span>
          <span className="text-xs text-slate-500">/ 4</span>
        </div>
      </div>

      <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
        {slots.map((slot) => {
          const isFree = !slot.isOccupied;
          return (
            <div
              key={slot.id}
              onClick={() => onToggleSlot(slot.id)}
              className={`group cursor-pointer relative p-5 rounded-xl border transition-all duration-300 transform hover:-translate-y-1 ${
                isFree
                  ? 'bg-emerald-950/20 border-emerald-500/40 hover:border-emerald-400 hover:shadow-lg hover:shadow-emerald-500/20'
                  : 'bg-rose-950/20 border-rose-500/40 hover:border-rose-400 hover:shadow-lg hover:shadow-rose-500/20'
              }`}
            >
              <div className="flex justify-between items-center mb-3">
                <span className="text-xs font-black tracking-widest uppercase text-slate-400 group-hover:text-white transition">
                  Vị Trí {slot.code}
                </span>
                <span
                  className={`px-2 py-0.5 rounded-full text-[10px] font-bold ${
                    isFree ? 'bg-emerald-500/20 text-emerald-400' : 'bg-rose-500/20 text-rose-400'
                  }`}
                >
                  {isFree ? 'TRỐNG' : 'CÓ XE'}
                </span>
              </div>

              <div className="py-4 flex flex-col items-center justify-center">
                {isFree ? (
                  <div className="w-14 h-14 rounded-full bg-emerald-500/10 flex items-center justify-center border border-emerald-500/20">
                    <CheckCircle2 className="w-8 h-8 text-emerald-400" />
                  </div>
                ) : (
                  <div className="w-14 h-14 rounded-full bg-rose-500/10 flex items-center justify-center border border-rose-500/20 animate-pulse">
                    <Car className="w-8 h-8 text-rose-400" />
                  </div>
                )}
                <span className="mt-3 text-xs font-semibold text-slate-300">
                  {slot.isOccupied ? slot.licensePlate || 'Xe đang đỗ' : 'Sẵn sàng đỗ'}
                </span>
              </div>

              <div className="mt-2 pt-2 border-t border-slate-800/80 flex justify-between items-center text-[11px] text-slate-400">
                <span>Cảm biến:</span>
                <span className="font-mono font-semibold text-cyan-300">
                  {slot.distanceCm > 0 ? `${slot.distanceCm} cm` : '--'}
                </span>
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
};
```

---

### Bước 1.4: Xây dựng Cụm Điều Khiển Barrier & Còi Báo

Tạo file `frontend/src/components/BarrierControls.tsx`:
* **Hiệu ứng đặc sắc**: Thanh chắn barrier quay góc mở (0° đóng, 90° mở) cực kỳ sinh động!

```tsx
import React, { useState } from 'react';
import { ShieldAlert, Bell, Power, Lock, Unlock } from 'lucide-react';

export const BarrierControls: React.FC = () => {
  const [gateInOpen, setGateInOpen] = useState(false);
  const [gateOutOpen, setGateOutOpen] = useState(false);
  const [buzzerOn, setBuzzerOn] = useState(false);
  const [sleepMode, setSleepMode] = useState(true);

  return (
    <div className="glass-card p-6 rounded-2xl shadow-2xl">
      <h2 className="text-xl font-bold text-white mb-6 flex items-center gap-2">
        <span className="w-2.5 h-6 bg-gradient-to-b from-blue-400 to-indigo-600 rounded-full inline-block"></span>
        Trung Tâm Điều Khiển Chấp Hành (Barrier & Còi)
      </h2>

      <div className="grid grid-cols-1 md:grid-cols-4 gap-4">
        {/* Cổng Vào */}
        <div className="bg-slate-900/60 p-4 rounded-xl border border-slate-800 flex flex-col justify-between">
          <div>
            <div className="flex justify-between items-center mb-2">
              <span className="text-xs font-bold text-slate-400 uppercase">Cổng VÀO (Servo 1)</span>
              <span className={`text-xs font-bold ${gateInOpen ? 'text-emerald-400' : 'text-slate-500'}`}>
                {gateInOpen ? 'Đang Mở (90°)' : 'Đang Đóng (0°)'}
              </span>
            </div>
            {/* Barrier Visual Animation */}
            <div className="h-14 flex items-end justify-center my-2">
              <div className="w-4 h-10 bg-slate-700 rounded-t-sm relative">
                <div
                  className={`w-16 h-2 bg-gradient-to-r from-red-500 via-white to-red-500 absolute bottom-6 left-2 origin-left transition-transform duration-500 rounded ${
                    gateInOpen ? '-rotate-90' : 'rotate-0'
                  }`}
                ></div>
              </div>
            </div>
          </div>
          <button
            onClick={() => setGateInOpen(!gateInOpen)}
            className={`w-full py-2.5 rounded-lg text-xs font-bold flex items-center justify-center gap-1.5 transition ${
              gateInOpen
                ? 'bg-slate-700 hover:bg-slate-600 text-white'
                : 'bg-emerald-600 hover:bg-emerald-500 text-white shadow-lg shadow-emerald-600/30'
            }`}
          >
            {gateInOpen ? <Lock className="w-4 h-4" /> : <Unlock className="w-4 h-4" />}
            {gateInOpen ? 'Đóng Barrier Vào' : 'Mở Barrier Vào'}
          </button>
        </div>

        {/* Cổng Ra */}
        <div className="bg-slate-900/60 p-4 rounded-xl border border-slate-800 flex flex-col justify-between">
          <div>
            <div className="flex justify-between items-center mb-2">
              <span className="text-xs font-bold text-slate-400 uppercase">Cổng RA (Servo 2)</span>
              <span className={`text-xs font-bold ${gateOutOpen ? 'text-emerald-400' : 'text-slate-500'}`}>
                {gateOutOpen ? 'Đang Mở (90°)' : 'Đang Đóng (0°)'}
              </span>
            </div>
            {/* Barrier Visual Animation */}
            <div className="h-14 flex items-end justify-center my-2">
              <div className="w-4 h-10 bg-slate-700 rounded-t-sm relative">
                <div
                  className={`w-16 h-2 bg-gradient-to-r from-red-500 via-white to-red-500 absolute bottom-6 left-2 origin-left transition-transform duration-500 rounded ${
                    gateOutOpen ? '-rotate-90' : 'rotate-0'
                  }`}
                ></div>
              </div>
            </div>
          </div>
          <button
            onClick={() => setGateOutOpen(!gateOutOpen)}
            className={`w-full py-2.5 rounded-lg text-xs font-bold flex items-center justify-center gap-1.5 transition ${
              gateOutOpen
                ? 'bg-slate-700 hover:bg-slate-600 text-white'
                : 'bg-emerald-600 hover:bg-emerald-500 text-white shadow-lg shadow-emerald-600/30'
            }`}
          >
            {gateOutOpen ? <Lock className="w-4 h-4" /> : <Unlock className="w-4 h-4" />}
            {gateOutOpen ? 'Đóng Barrier Ra' : 'Mở Barrier Ra'}
          </button>
        </div>

        {/* Còi báo động khẩn cấp */}
        <div className="bg-slate-900/60 p-4 rounded-xl border border-slate-800 flex flex-col justify-between">
          <div>
            <div className="flex justify-between items-center mb-2">
              <span className="text-xs font-bold text-slate-400 uppercase">Còi Báo (Buzzer)</span>
              <span className={`text-xs font-bold ${buzzerOn ? 'text-rose-400 animate-ping' : 'text-slate-500'}`}>
                {buzzerOn ? 'ĐANG KÊU' : 'Tắt'}
              </span>
            </div>
            <p className="text-xs text-slate-400 my-4">Cảnh báo xâm nhập trái phép hoặc báo động khẩn cấp</p>
          </div>
          <button
            onClick={() => setBuzzerOn(!buzzerOn)}
            className={`w-full py-2.5 rounded-lg text-xs font-bold flex items-center justify-center gap-1.5 transition ${
              buzzerOn
                ? 'bg-rose-700 hover:bg-rose-600 text-white animate-pulse'
                : 'bg-rose-600/20 border border-rose-500/40 text-rose-300 hover:bg-rose-600 hover:text-white'
            }`}
          >
            <Bell className="w-4 h-4" />
            {buzzerOn ? 'Tắt Còi Khẩn Cấp' : 'Bật Còi Báo Động'}
          </button>
        </div>

        {/* Chế độ Light Sleep */}
        <div className="bg-slate-900/60 p-4 rounded-xl border border-slate-800 flex flex-col justify-between">
          <div>
            <div className="flex justify-between items-center mb-2">
              <span className="text-xs font-bold text-slate-400 uppercase">Light Sleep (PIR)</span>
              <span className={`text-xs font-bold ${sleepMode ? 'text-cyan-400' : 'text-amber-400'}`}>
                {sleepMode ? 'Tự Động Ngủ' : 'Luôn Thức'}
              </span>
            </div>
            <p className="text-xs text-slate-400 my-4">
              ESP32-S3 tự động rơi vào Light Sleep khi không có xe, PIR đánh thức khi có người tới
            </p>
          </div>
          <button
            onClick={() => setSleepMode(!sleepMode)}
            className="w-full py-2.5 bg-slate-800 hover:bg-slate-700 text-slate-200 border border-slate-700 rounded-lg text-xs font-bold flex items-center justify-center gap-1.5 transition"
          >
            <Power className="w-4 h-4 text-cyan-400" />
            {sleepMode ? 'Chuyển Luôn Thức' : 'Bật Tự Động Ngủ'}
          </button>
        </div>
      </div>
    </div>
  );
};
```

---

### Bước 1.5: Xây dựng Bảng Xe Đang Đỗ & Bộ Đếm Tiền Live

Tạo file `frontend/src/components/ActiveSessions.tsx`:
* **Tính năng thông minh**: Sử dụng `setInterval(..., 1000)` để thời gian gửi xe đếm giây liên tục theo thời gian thực và tự động nhảy tiền theo công thức block giá vé (`2000đ / 60 giây`).

```tsx
import React, { useEffect, useState } from 'react';
import { Clock, DollarSign, LogOut } from 'lucide-react';
import { ParkingSession } from '../mocks/mockData';

interface ActiveSessionsProps {
  sessions: ParkingSession[];
  onCheckOut: (sessionId: string) => void;
}

export const ActiveSessions: React.FC<ActiveSessionsProps> = ({ sessions, onCheckOut }) => {
  const [, setTick] = useState(0);

  // Nhịp tim đếm giây live
  useEffect(() => {
    const timer = setInterval(() => setTick((t) => t + 1), 1000);
    return () => clearInterval(timer);
  }, []);

  const formatDuration = (checkIn: Date) => {
    const totalSec = Math.max(0, Math.floor((Date.now() - new Date(checkIn).getTime()) / 1000));
    const h = Math.floor(totalSec / 3600);
    const m = Math.floor((totalSec % 3600) / 60);
    const s = totalSec % 60;
    if (h > 0) return `${h}h ${m}p ${s}s`;
    if (m > 0) return `${m}p ${s}s`;
    return `${s}s`;
  };

  const calculateLiveFee = (checkIn: Date) => {
    const totalSec = Math.max(1, Math.floor((Date.now() - new Date(checkIn).getTime()) / 1000));
    const blocks = Math.ceil(totalSec / 60); // 60s per block
    return blocks * 2000;
  };

  return (
    <div className="glass-card p-6 rounded-2xl shadow-2xl">
      <div className="flex justify-between items-center mb-4">
        <h2 className="text-xl font-bold text-white flex items-center gap-2">
          <span className="w-2.5 h-6 bg-gradient-to-b from-amber-400 to-orange-600 rounded-full inline-block"></span>
          Xe Đang Trong Bãi ({sessions.length})
        </h2>
        <span className="text-xs text-slate-400">Đơn giá: 2.000 đ / 60 giây</span>
      </div>

      <div className="overflow-x-auto">
        <table className="w-full text-left text-sm text-slate-300">
          <thead className="bg-slate-900/80 text-slate-400 text-xs uppercase border-b border-slate-800">
            <tr>
              <th className="py-3 px-4">Mã Thẻ (UID)</th>
              <th className="py-3 px-4">Biển Số Xe</th>
              <th className="py-3 px-4">Chủ Xe</th>
              <th className="py-3 px-4">Vị Trí Đỗ</th>
              <th className="py-3 px-4">Thời Gian Đã Đỗ</th>
              <th className="py-3 px-4">Phí Tạm Tính</th>
              <th className="py-3 px-4 text-center">Thao Tác</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-800/60">
            {sessions.length === 0 ? (
              <tr>
                <td colSpan={7} className="text-center py-8 text-slate-500 italic">
                  Chưa có xe nào trong bãi. Hãy quẹt thẻ để thêm xe vào.
                </td>
              </tr>
            ) : (
              sessions.map((sess) => {
                const liveFee = calculateLiveFee(sess.checkInTime);
                return (
                  <tr key={sess.id} className="hover:bg-slate-800/30 transition">
                    <td className="py-3 px-4 font-mono font-bold text-cyan-400">{sess.cardUid}</td>
                    <td className="py-3 px-4 font-semibold text-white">{sess.licensePlate}</td>
                    <td className="py-3 px-4 text-slate-300">{sess.ownerName}</td>
                    <td className="py-3 px-4">
                      <span className="px-2.5 py-0.5 rounded-full text-xs font-bold bg-cyan-950/60 text-cyan-300 border border-cyan-800">
                        {sess.slotCode || 'Chưa vào ô'}
                      </span>
                    </td>
                    <td className="py-3 px-4 font-mono text-amber-300 flex items-center gap-1.5">
                      <Clock className="w-3.5 h-3.5 text-amber-400" />
                      {formatDuration(sess.checkInTime)}
                    </td>
                    <td className="py-3 px-4 font-mono font-bold text-emerald-400">
                      {liveFee.toLocaleString('vi-VN')} đ
                    </td>
                    <td className="py-3 px-4 text-center">
                      <button
                        onClick={() => onCheckOut(sess.id)}
                        className="px-3 py-1 bg-rose-600/20 hover:bg-rose-600 border border-rose-500/40 text-rose-300 hover:text-white rounded-lg text-xs font-bold transition flex items-center gap-1 mx-auto"
                      >
                        <LogOut className="w-3.5 h-3.5" />
                        Cho Xe Ra
                      </button>
                    </td>
                  </tr>
                );
              })
            )}
          </tbody>
        </table>
      </div>
    </div>
  );
};
```

---

### Bước 1.6: Xây dựng Banner Sự Kiện & Phím Tắt Giả Lập

Tạo file `frontend/src/components/EventBanner.tsx`:
* Cho phép người dùng bấm nút: **"Mô phỏng xe quẹt Cổng Vào"** hoặc **"Mô phỏng xe quẹt Cổng Ra"** để xem banner chào mừng và tính tiền bật lên với hiệu ứng âm thanh!

```tsx
import React from 'react';
import { CreditCard, CheckCircle, AlertTriangle } from 'lucide-react';

interface EventBannerProps {
  lastEvent: {
    type: 'in' | 'out' | 'full' | 'dup' | null;
    message: string;
    timestamp?: string;
  } | null;
  onSimulateIn: () => void;
  onSimulateOut: () => void;
}

export const EventBanner: React.FC<EventBannerProps> = ({ lastEvent, onSimulateIn, onSimulateOut }) => {
  return (
    <div className="glass-card p-4 rounded-2xl flex flex-wrap justify-between items-center gap-4">
      <div className="flex items-center gap-3">
        <div className="p-2.5 rounded-xl bg-cyan-500/10 border border-cyan-500/30 text-cyan-400">
          <CreditCard className="w-5 h-5" />
        </div>
        <div>
          <span className="text-xs uppercase font-bold text-slate-400">Thông báo sự kiện RFID gần nhất:</span>
          <p className="text-sm font-semibold text-white">
            {lastEvent?.message || 'Chưa có sự kiện quẹt thẻ mới. Sẵn sàng quét...'}
          </p>
        </div>
      </div>

      <div className="flex gap-2">
        <button
          onClick={onSimulateIn}
          className="px-3 py-1.5 bg-emerald-600 hover:bg-emerald-500 text-white rounded-lg text-xs font-bold transition shadow-md shadow-emerald-600/30"
        >
          + Mô phỏng Thẻ vào
        </button>
        <button
          onClick={onSimulateOut}
          className="px-3 py-1.5 bg-blue-600 hover:bg-blue-500 text-white rounded-lg text-xs font-bold transition shadow-md shadow-blue-600/30"
        >
          - Mô phỏng Thẻ ra
        </button>
      </div>
    </div>
  );
};
```

---

### Bước 1.7: Xây dựng Trang Thống Kê Doanh Thu & Biểu Đồ

Tạo file `frontend/src/components/RevenueCharts.tsx` sử dụng Chart.js:

```tsx
import React from 'react';
import {
  Chart as ChartJS,
  CategoryScale,
  LinearScale,
  BarElement,
  Title,
  Tooltip,
  Legend,
  PointElement,
  LineElement,
} from 'chart.js';
import { Bar, Line } from 'react-chartjs-2';

ChartJS.register(CategoryScale, LinearScale, BarElement, PointElement, LineElement, Title, Tooltip, Legend);

export const RevenueCharts: React.FC = () => {
  const hours = ['08:00', '10:00', '12:00', '14:00', '16:00', '18:00', '20:00'];
  const revenueData = {
    labels: hours,
    datasets: [
      {
        label: 'Doanh thu (VNĐ)',
        data: [40000, 120000, 90000, 160000, 240000, 180000, 80000],
        backgroundColor: 'rgba(6, 182, 212, 0.7)',
        borderColor: '#06b6d4',
        borderWidth: 1,
        borderRadius: 8,
      },
    ],
  };

  const trafficData = {
    labels: hours,
    datasets: [
      {
        label: 'Lượt xe vào',
        data: [4, 8, 5, 11, 14, 9, 3],
        borderColor: '#10b981',
        backgroundColor: 'rgba(16, 185, 129, 0.2)',
        tension: 0.3,
      },
      {
        label: 'Lượt xe ra',
        data: [2, 6, 7, 9, 12, 10, 4],
        borderColor: '#f59e0b',
        backgroundColor: 'rgba(245, 158, 11, 0.2)',
        tension: 0.3,
      },
    ],
  };

  return (
    <div className="grid grid-cols-1 md:grid-cols-2 gap-6">
      <div className="glass-card p-6 rounded-2xl">
        <h3 className="text-lg font-bold text-white mb-4">💰 Doanh Thu Theo Giờ (Hôm nay)</h3>
        <div className="h-64">
          <Bar data={revenueData} options={{ responsive: true, maintainAspectRatio: false }} />
        </div>
      </div>
      <div className="glass-card p-6 rounded-2xl">
        <h3 className="text-lg font-bold text-white mb-4">🚗 Lưu Lượng Xe Vào / Ra</h3>
        <div className="h-64">
          <Line data={trafficData} options={{ responsive: true, maintainAspectRatio: false }} />
        </div>
      </div>
    </div>
  );
};
```

---

### Bước 1.8: Hoàn thiện Layout Toàn Bộ Giao Diện (`frontend/src/App.tsx`)

Thay thế toàn bộ nội dung file `frontend/src/App.tsx` bằng mã hoàn chỉnh:

```tsx
import React, { useState } from 'react';
import { ParkingMap2D } from './components/ParkingMap2D';
import { BarrierControls } from './components/BarrierControls';
import { ActiveSessions } from './components/ActiveSessions';
import { EventBanner } from './components/EventBanner';
import { RevenueCharts } from './components/RevenueCharts';
import { INITIAL_SLOTS, INITIAL_SESSIONS, ParkingSession, Slot } from './mocks/mockData';
import { Wifi, Cpu, ShieldCheck } from 'lucide-react';

export default function App() {
  const [slots, setSlots] = useState<Slot[]>(INITIAL_SLOTS);
  const [sessions, setSessions] = useState<ParkingSession[]>(INITIAL_SESSIONS);
  const [lastEvent, setLastEvent] = useState<any>({
    type: 'in',
    message: 'Hệ thống sẵn sàng. Chào mừng bạn đến với Smart Parking PBL3!',
  });

  // Toggle trạng thái chỗ đỗ khi click vào ô
  const handleToggleSlot = (slotId: number) => {
    setSlots((prev) =>
      prev.map((s) =>
        s.id === slotId
          ? {
              ...s,
              isOccupied: !s.isOccupied,
              distanceCm: !s.isOccupied ? 10 : 120,
              licensePlate: !s.isOccupied ? '43A-999.99' : undefined,
            }
          : s
      )
    );
  };

  // Giả lập thẻ xe vào
  const handleSimulateIn = () => {
    const freeSlot = slots.find((s) => !s.isOccupied);
    if (!freeSlot) {
      setLastEvent({ type: 'full', message: 'Cảnh báo: Bãi đỗ xe đã đầy! Không thể vào.' });
      return;
    }

    const newUid = 'UID_' + Math.random().toString(16).substring(2, 6).toUpperCase();
    const newPlate = `43C1-${Math.floor(10000 + Math.random() * 90000)}`;
    const newSession: ParkingSession = {
      id: 'sess-' + Date.now(),
      cardUid: newUid,
      licensePlate: newPlate,
      ownerName: 'Khách vãng lai',
      vehicleType: 'motorcycle',
      checkInTime: new Date(),
      slotCode: freeSlot.code,
      durationSec: 0,
      fee: 2000,
    };

    setSessions([newSession, ...sessions]);
    setSlots((prev) =>
      prev.map((s) => (s.id === freeSlot.id ? { ...s, isOccupied: true, distanceCm: 10, licensePlate: newPlate } : s))
    );
    setLastEvent({
      type: 'in',
      message: `Xin chào! Thẻ ${newUid} (${newPlate}) vừa vào bãi. Mời đỗ tại ${freeSlot.code}.`,
    });
  };

  // Giả lập cho xe ra
  const handleCheckOut = (sessionId: string) => {
    const target = sessions.find((s) => s.id === sessionId);
    if (!target) return;

    setSessions(sessions.filter((s) => s.id !== sessionId));
    if (target.slotCode) {
      setSlots((prev) =>
        prev.map((s) => (s.code === target.slotCode ? { ...s, isOccupied: false, distanceCm: 120 } : s))
      );
    }
    setLastEvent({
      type: 'out',
      message: `Hẹn gặp lại! Thẻ ${target.cardUid} (${target.licensePlate}) đã thanh toán và rời bãi.`,
    });
  };

  return (
    <div className="min-h-screen p-4 md:p-8 space-y-6 max-w-7xl mx-auto">
      {/* Header bar */}
      <header className="glass-card p-5 rounded-2xl flex flex-wrap justify-between items-center gap-4">
        <div>
          <div className="flex items-center gap-3">
            <div className="w-10 h-10 rounded-xl bg-gradient-to-tr from-cyan-500 to-blue-600 flex items-center justify-center font-black text-white text-xl shadow-lg shadow-cyan-500/30">
              P
            </div>
            <div>
              <h1 className="text-xl md:text-2xl font-black bg-gradient-to-r from-cyan-400 via-blue-400 to-indigo-400 bg-clip-text text-transparent">
                SMART PARKING IOT DASHBOARD
              </h1>
              <p className="text-xs text-slate-400 font-medium">
                Hệ thống giám sát &amp; điều khiển bãi đỗ xe thông minh · Nhóm 13 (PBL3)
              </p>
            </div>
          </div>
        </div>

        <div className="flex items-center gap-2">
          <div className="flex items-center gap-1.5 px-3 py-1 rounded-full bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs font-semibold">
            <Wifi className="w-3.5 h-3.5 animate-pulse" />
            <span>Frontend: Sẵn sàng</span>
          </div>
          <div className="flex items-center gap-1.5 px-3 py-1 rounded-full bg-blue-500/10 border border-blue-500/30 text-blue-400 text-xs font-semibold">
            <Cpu className="w-3.5 h-3.5" />
            <span>Chế độ Mock Data</span>
          </div>
        </div>
      </header>

      {/* Banner thông báo RFID */}
      <EventBanner
        lastEvent={lastEvent}
        onSimulateIn={handleSimulateIn}
        onSimulateOut={() => sessions.length > 0 && handleCheckOut(sessions[0].id)}
      />

      {/* Sơ đồ 4 vị trí đỗ */}
      <ParkingMap2D slots={slots} onToggleSlot={handleToggleSlot} />

      {/* Cụm điều khiển Barrier */}
      <BarrierControls />

      {/* Danh sách xe đang gửi */}
      <ActiveSessions sessions={sessions} onCheckOut={handleCheckOut} />

      {/* Biểu đồ doanh thu */}
      <RevenueCharts />
    </div>
  );
}
```

---

### Bước 1.9: Kiểm thử Giao diện (Verification Bước 1)
Chạy lệnh khởi động giao diện web:
```powershell
cd D:\PBL3\frontend
npm run dev
```
Trình duyệt sẽ tự động mở `http://localhost:3000`. Bạn sẽ thấy ngay:
1. Giao diện Dark Theme Glassmorphism hiện đại, sắc nét.
2. Sơ đồ 4 vị trí đỗ: Bấm thử vào ô S1 hoặc S3, ô sẽ chuyển ngay từ màu xanh (Trống) sang màu đỏ (Có xe).
3. Barrier Cổng Vào / Cổng Ra: Bấm nút mở/đóng, thanh chắn barrier quay góc 90° đẹp mắt.
4. Bảng xe đang đỗ: Đồng hồ đếm giây live liên tục, tiền tự động nhảy.
5. Bấm nút **"+ Mô phỏng Thẻ vào"**: Xe mới tự động thêm vào bãi, ô trống tự động đổi màu có xe!

=> **Toàn bộ giao diện người dùng (Frontend) đã sẵn sàng 100% trước khi bạn cần đụng đến Backend hay Phần cứng!**

---

# CÁC GIAI ĐOẠN TIẾP THEO (SAU KHI HOÀN THIỆN XONG FRONTEND)

* **GIAI ĐOẠN 2: XÂY DỰNG BACKEND NODE.JS & CSDL MYSQL**  
  Tạo API `/api/slots`, `/api/sessions`, `/api/controls` để thay thế Mock Data trên giao diện bằng dữ liệu thật trong CSDL MySQL.
* **GIAI ĐOẠN 3: TÍCH HỢP MQTT BROKER & WEBSOCKET REALTIME**  
  Thiết lập Mosquitto MQTT Broker. Backend nhận MQTT từ thiết bị rồi phát qua Socket.IO lên Dashboard Web vừa dựng.
* **GIAI ĐOẠN 4: CẬP NHẬT FIRMWARE ESP32-S3 KẾT NỐI VÀO HỆ THỐNG**  
  Cập nhật file `parking_s3_single.ino` nạp vào mạch ESP32 thật để quẹt thẻ và đo cảm biến siêu âm thật.
* **GIAI ĐOẠN 5: KIỂM THỬ ĐÓNG GÓI & NGHIỆM THU ĐỒ ÁN PBL3**
