// ============================================================
//  BAI DO XE THONG MINH - ESP32-S3 N16R8 (MQTT REALTIME ARCHITECTURE)
//  Ket noi truc tiep Standalone Backend & Embedded MQTT Broker (Port 1883)
//  - 2x RFID RC522 (Cong Vao / Cong Ra) qua MQTT Topic parking/rfid/scan
//  - 2x Servo SG90 (Barrier 0 - 90 do) nhan lenh parking/barrier/control
//  - 4x HC-SR04 (4 cho do) gui trang thai qua parking/slots/S1..S4
//  - OLED SSD1306 128x64 I2C + Buzzer bao dong (PIN 48)
//  - Che do Realtime 100% lien tuc, khong ngat quang ket noi
// ============================================================
#include <WiFi.h>
#include <PubSubClient.h>
#include <ArduinoJson.h>
#include <SPI.h>
#include <MFRC522.h>
#include <U8g2lib.h>
#include <time.h>
#include "esp_sleep.h"
#include "driver/gpio.h"

// ---------------- CẤU HÌNH WIFI & MÁY CHỦ MQTT ----------------
// Dien thong tin mang WiFi va dia chi IP may tinh cua ban
const char *WIFI_SSID    = "Biii (YP)";          // Ten WiFi cua ban
const char *WIFI_PASS    = "30081505.";         // Mat khau WiFi
const char *SERVER_HOST  = "172.20.10.2";        // IP may tinh (kiem tra bang lenh 'ipconfig')
const int   MQTT_PORT    = 1883;                 // Cong MQTT Broker Standalone

#define BLOCK_SEC        60        // Tinh phi theo moi 60 s (lam tron len)
#define FEE_PER_BLOCK    5000      // 2.000 d / block 60s
#define SLOT_CM          10        // < 10 cm = co xe (vat can phai gan duoi 10cm moi bao co xe)
#define MAX_SESS         8         // Toi da 8 xe

// ---------------- SO DO CHAN PHAN CUNG (GIU NGUYEN 100%) ----------------
#define RFID_SCK   1
#define RFID_MOSI  2
#define RFID_MISO  14
#define RFID_SS1   21            // Cong VAO
#define RFID_SS2   47            // Cong RA
#define RFID_RST   0xFF          // RST noi 3V3
#define SERVO1_PIN 41            // Barrier Cong VAO
#define SERVO2_PIN 42            // Barrier Cong RA
#define PIR1_PIN   6             // PIR Cong VAO
#define PIR2_PIN   7             // PIR Cong RA
#define BUZZER_PIN 48            // Coi bao
#define LED1_PIN       38        // LED Cong VAO: HIGH xanh / LOW do
#define LED2_GREEN_PIN 45        // LED Cong RA (Xanh)
#define LED2_RED_PIN   46        // LED Cong RA (Do)
#define OLED_SDA   4
#define OLED_SCL   5

// 4 Cho do (S1 - S4)
const uint8_t TRIG[4]    = { 3,  9, 10, 11};
const uint8_t ECHO[4]    = {12, 13, 15, 16};   // ECHO qua cau phan ap
const uint8_t SLOTLED[4] = {17, 18, 39, 40};  // HIGH = Xanh (trong), LOW = Do (co xe)

// ---------------- THIET LAP NGUON & CHU KY ----------------
#define SERVO_FREQ     50
#define SERVO_BITS     14
#define ANGLE_CLOSE    90
#define ANGLE_OPEN     0
#define OPEN_TIME_MS   5000      // Barrier mo 5s tu dong dong
#define AWAKE_MS       60000     // 1 phut (60s) giu thuc ngoai vi sau khi PIR phat hien xe
#define DEBOUNCE       2         // So lan do lien tiep de xac nhan doi trang thai

MFRC522 rfid[2] = {MFRC522(RFID_SS1, RFID_RST), MFRC522(RFID_SS2, RFID_RST)};
U8G2_SSD1306_128X64_NONAME_F_HW_I2C u8g2(U8G2_R0, U8X8_PIN_NONE, OLED_SCL, OLED_SDA);

const int servoPin[2] = {SERVO1_PIN, SERVO2_PIN};
const uint8_t holdPins[] = {LED1_PIN, LED2_GREEN_PIN, LED2_RED_PIN, 17, 18, 39, 40};

// ---------------- TRANG THAI HE THONG ----------------
bool occ[4] = {false, false, false, false};
int  dist[4] = {-1, -1, -1, -1};
uint8_t dbc[4] = {0, 0, 0, 0};
uint8_t sensorIdx = 0;
uint32_t lastSensor = 0;

bool manual[2] = {false, false};
uint32_t autoUntil[2] = {0, 0};
bool isOpen[2] = {false, false};
bool scan[2] = {false, false};
bool rfidOn[2] = {false, false};
bool oledOn = true;
bool isStandby = false;          // Smart Standby (ngu ngoai vi: OLED & RFID tat de tiet kiem dien)
int  lastPirTrigger = 0;         // 1: Cong Vao, 2: Cong Ra

bool buzzerOn = false;
int serverFreeSlots = -1;        // So cho trong dong bo tu Backend (tinh ca o assigned/booked/obstacle)

uint32_t stayAwakeUntil = 0, resultUntil = 0, lastDraw = 0;
String rl1, rl2, rl3;

// ---------------- HANG DOI MANG & MQTT (CORE 0) ----------------
struct NetJob {
    uint8_t type;         // 1: Scan Card, 2: Slot Update
    char uid[21];
    uint8_t gate;
    uint8_t slotIdx;
    bool isOcc;
    int distance;
};

QueueHandle_t netQueue;
WiFiClient wifiClient;
PubSubClient mqttClient(wifiClient);

// ---------------- TIEN ICH COI & SERVO ----------------
void servoWrite(int pin, int angle) {
    int us = map(angle, 0, 180, 500, 2400);
    ledcWrite(pin, (uint32_t)((float)us / 20000.0f * ((1 << SERVO_BITS) - 1)));
}

void beep(int times, int onMs, int offMs) {
    for (int i = 0; i < times; i++) {
        digitalWrite(BUZZER_PIN, HIGH); delay(onMs);
        digitalWrite(BUZZER_PIN, LOW);
        if (i < times - 1) delay(offMs);
    }
}

String fmtDur(uint32_t s) {
    if (s >= 3600) return String(s / 3600) + "g " + String((s % 3600) / 60) + "p";
    if (s >= 60)   return String(s / 60) + "p " + String(s % 60) + "s";
    return String(s) + "s";
}

String fmtMoney(uint32_t v) {
    String s = String(v), o = "";
    int n = s.length();
    for (int i = 0; i < n; i++) {
        o += s[i];
        if ((n - i - 1) % 3 == 0 && i < n - 1) o += '.';
    }
    return o + " d";
}

int freeSlotCount() {
    if (mqttClient.connected() && serverFreeSlots >= 0) {
        return constrain(serverFreeSlots, 0, 4);
    }
    int n = 0;
    for (int i = 0; i < 4; i++) n += !occ[i];
    return n;
}

void setResult(const String &a, const String &b, const String &c, uint32_t ms) {
    rl1 = a; rl2 = b; rl3 = c;
    resultUntil = millis() + ms;
}

// ---------------- OLED DISPLAY (128x64) ----------------
void oledPower(bool on) {
    if (on == oledOn) return;
    oledOn = on;
    u8g2.setPowerSave(on ? 0 : 1);
    if (on) {
        drawScreen();
    }
}

void drawScreen() {
    if (!oledOn || isStandby) return;
    u8g2.clearBuffer();

    if ((int32_t)(resultUntil - millis()) > 0) {
        // Hien thi ket qua quet the (3 dong lon)
        u8g2.setFont(u8g2_font_7x13B_tf);
        u8g2.drawStr(0, 16, rl1.substring(0, 18).c_str());
        u8g2.setFont(u8g2_font_6x10_tf);
        u8g2.drawStr(0, 36, rl2.substring(0, 21).c_str());
        u8g2.setFont(u8g2_font_7x13B_tf);
        u8g2.drawStr(0, 58, rl3.substring(0, 18).c_str());
    } else {
        // Hien thi man hinh cho mac dinh
        u8g2.setFont(u8g2_font_6x10_tf);
        u8g2.drawStr(16, 9, "BAI DO XE THONG MINH");
        u8g2.drawHLine(0, 12, 128);
        u8g2.setFont(u8g2_font_7x13B_tf);
        u8g2.drawStr(0, 28, isOpen[0] ? "Cong VAO: MO" : "Cong VAO: DONG");
        u8g2.drawStr(0, 42, isOpen[1] ? "Cong RA : MO" : "Cong RA : DONG");
        u8g2.setFont(u8g2_font_6x10_tf);
        char b[32];
        const char *netState = WiFi.status() == WL_CONNECTED ? (mqttClient.connected() ? "[MQTT OK]" : "[WiFi OK]") : "[Offline]";
        snprintf(b, sizeof(b), "Trong: %d/4 %s", freeSlotCount(), netState);
        u8g2.drawStr(0, 54, b);

        uint32_t remSec = 0;
        if (stayAwakeUntil > millis()) {
            remSec = (stayAwakeUntil - millis() + 999) / 1000;
        }
        if (remSec > 60) remSec = 60;
        char statusStr[32];
        if (lastPirTrigger == 1) {
            snprintf(statusStr, sizeof(statusStr), "Vao: Quet the (%ds)", remSec);
        } else if (lastPirTrigger == 2) {
            snprintf(statusStr, sizeof(statusStr), "Ra: Quet the (%ds)", remSec);
        } else {
            snprintf(statusStr, sizeof(statusStr), "San sang (%ds)", remSec);
        }
        u8g2.drawStr(0, 64, statusStr);
    }
    u8g2.sendBuffer();
}

// ---------------- LED & DIEU KHIEN BARRIER ----------------
void updateGateLeds() {
    digitalWrite(LED1_PIN, isOpen[0] ? HIGH : LOW);
    digitalWrite(LED2_GREEN_PIN, isOpen[1] ? HIGH : LOW);
    digitalWrite(LED2_RED_PIN, isOpen[1] ? LOW : HIGH);
}

void updateGates() {
    for (int i = 0; i < 2; i++) {
        bool want = manual[i] || (autoUntil[i] > 0 && millis() < autoUntil[i]);
        if (want != isOpen[i]) {
            isOpen[i] = want;
            servoWrite(servoPin[i], want ? ANGLE_OPEN : ANGLE_CLOSE);
            Serial.printf(">> Cổng %s: %s (Góc %d độ)\n", i == 0 ? "VÀO" : "RA", want ? "MỞ" : "ĐÓNG", want ? ANGLE_OPEN : ANGLE_CLOSE);
        }
        if (autoUntil[i] > 0 && millis() >= autoUntil[i]) {
            autoUntil[i] = 0;
        }
    }
    updateGateLeds();
}

// ---------------- CAM BIEN SIEU AM CHO DO (HC-SR04) ----------------
int measureCm(int i) {
    digitalWrite(TRIG[i], LOW);  delayMicroseconds(3);
    digitalWrite(TRIG[i], HIGH); delayMicroseconds(10);
    digitalWrite(TRIG[i], LOW);
    unsigned long d = pulseIn(ECHO[i], HIGH, 25000);
    return d == 0 ? -1 : (int)(d * 0.0343f / 2);
}

void updateSlotLed(int i) {
    digitalWrite(SLOTLED[i], occ[i] ? LOW : HIGH);
}

void evalSensor(int i) {
    dist[i] = measureCm(i);
    bool raw = (dist[i] > 0 && dist[i] < SLOT_CM);

    // In log dinh ky moi 2 giay va dong bo khoang cach thuc te len MQTT Broker
    static uint32_t lastPrint = 0;
    if (i == 0 && millis() - lastPrint > 2000) {
        lastPrint = millis();
        Serial.printf("[DO KHOANG CACH HC-SR04] S1: %d cm | S2: %d cm | S3: %d cm | S4: %d cm\n", dist[0], dist[1], dist[2], dist[3]);

        // Dong bo dinh ky khoang cach cua 4 cho do len MQTT de Web Dashboard luon cap nhat Realtime
        for (int s = 0; s < 4; s++) {
            if (dist[s] > 0) {
                NetJob job;
                job.type = 2;
                job.slotIdx = s + 1;
                job.isOcc = occ[s];
                job.distance = dist[s];
                xQueueSend(netQueue, &job, 0);
            }
        }
    }

    if (raw == occ[i]) {
        dbc[i] = 0;
    } else if (++dbc[i] >= DEBOUNCE) {
        occ[i] = raw;
        dbc[i] = 0;
        updateSlotLed(i);
        Serial.printf(">>> [HC-SR04 DOI TRANG THAI] Chỗ S%d: %s (Khoảng cách: %d cm)\n", i + 1, occ[i] ? "CÓ XE" : "TRỐNG", dist[i]);

        if (!isStandby) {
            stayAwakeUntil = max(stayAwakeUntil, millis() + 5000);
        }

        // Gui cap nhat len MQTT Broker
        NetJob job;
        job.type = 2;
        job.slotIdx = i + 1;
        job.isOcc = occ[i];
        job.distance = dist[i];
        xQueueSend(netQueue, &job, 0);
    }
}

void sensorStep() {
    if (millis() - lastSensor < 100) return;
    lastSensor = millis();
    evalSensor(sensorIdx);
    sensorIdx = (sensorIdx + 1) % 4;
}

void sensorRound() {
    for (int i = 0; i < 4; i++) {
        evalSensor(i);
        delay(20);
    }
}

// ---------------- QUET THE RFID RC522 ----------------
void ensureRfid(int i) {
    if (rfidOn[i]) return;
    rfid[i].PCD_Init();
    rfidOn[i] = true;
}

void rfidPower(int i, bool enable) {
    if (enable) {
        if (!rfidOn[i]) {
            rfid[i].PCD_Init();
            rfidOn[i] = true;
        }
        scan[i] = true;
    } else {
        if (rfidOn[i]) {
            rfid[i].PCD_AntennaOff();
            rfidOn[i] = false;
        }
        scan[i] = false;
    }
}

void handleCard(int g) {
    if (isStandby || !scan[g]) return;
    ensureRfid(g);
    MFRC522 &r = rfid[g];
    if (!r.PICC_IsNewCardPresent() || !r.PICC_ReadCardSerial()) return;

    char uid[21] = "";
    for (byte i = 0; i < r.uid.size && i < 10; i++) {
        char h[3];
        snprintf(h, sizeof(h), "%02X", r.uid.uidByte[i]);
        strcat(uid, h);
    }
    r.PICC_HaltA();
    r.PCD_StopCrypto1();

    Serial.printf("\n[RFID %d] Quẹt thẻ UID: %s\n", g + 1, uid);
    stayAwakeUntil = millis() + AWAKE_MS;

    NetJob job;
    job.type = 1;
    strncpy(job.uid, uid, sizeof(job.uid));
    job.gate = g + 1;
    xQueueSend(netQueue, &job, 0);

    setResult("DANG XU LY...", String("The ") + uid, "Cho Server...", 3000);
    drawScreen();
}

// ---------------- XỬ LÝ DỮ LIỆU MQTT TỪ BACKEND TRẢ VỀ ----------------
void mqttCallback(char* topic, byte* payload, unsigned int length) {
    char msg[length + 1];
    memcpy(msg, payload, length);
    msg[length] = '\0';

    // Bỏ qua các ký tự null hoặc khoảng trắng thừa ở đầu chuỗi (nếu có)
    char* cleanMsg = msg;
    while ((*cleanMsg == '\0' || *cleanMsg == ' ' || *cleanMsg == '\r' || *cleanMsg == '\n') && cleanMsg < msg + length) {
        cleanMsg++;
    }
    if (char* brace = strchr(cleanMsg, '{')) {
        cleanMsg = brace;
    }

    Serial.printf("[MQTT NHẬN ĐƯỢC] Topic: %s | Payload: %s\n", topic, cleanMsg);

    // Chỉ đánh thức hệ thống khi nhận lệnh điều khiển từ Web hoặc kết quả thẻ RFID
    bool isCommand = (strcmp(topic, "parking/barrier/control") == 0 ||
                      strcmp(topic, "parking/buzzer/control") == 0 ||
                      strcmp(topic, "parking/rfid/result") == 0);

    if (isCommand) {
        stayAwakeUntil = millis() + AWAKE_MS;
        if (isStandby) {
            isStandby = false;
            oledPower(true);
            rfidPower(0, true);
            rfidPower(1, true);
            Serial.println(">>> [WAKEUP] Nhận lệnh từ Web Dashboard/MQTT! Đánh thức ngoại vi...");
        }
    }

    JsonDocument doc;
    DeserializationError err = deserializeJson(doc, cleanMsg);
    if (err) {
        Serial.printf("[JSON ERROR] Không thể giải mã JSON! (%s)\n", err.c_str());
        return;
    }

    // 1. Phản hồi kết quả quẹt thẻ RFID
    if (strcmp(topic, "parking/rfid/result") == 0) {
        const char* status = doc["status"] | "error";
        int code = doc["code"] | 0;
        int gate = (doc["gate"] | 1) - 1;
        if (gate < 0 || gate > 1) gate = 0;
        const char* uid = doc["uid"] | "";

        if (strcmp(status, "success") == 0) {
            if (doc["free_slots"].is<int>()) {
                int srvFree = doc["free_slots"];
                serverFreeSlots = constrain(srvFree, 0, 4);
            }
            if (code == 1) {
                // Xe vào thành công -> Chỉ dẫn ô đỗ trên màn hình OLED!
                const char* plate = doc["license_plate"] | "";
                const char* slot = doc["slot_code"] | "";
                String line2 = (strlen(plate) > 0) ? String(plate) : (String("The ") + uid);
                String line3 = (strlen(slot) > 0) ? (String("Moi do o: ") + slot) : "Moi vao bai";
                setResult("XIN CHAO!", line2, line3, OPEN_TIME_MS);
                autoUntil[gate] = millis() + OPEN_TIME_MS;
                beep(1, 200, 0);
            } else if (code == 2) {
                // Xe ra thành công
                uint32_t dur = doc["duration_sec"] | 0;
                uint32_t fee = doc["total_fee"] | 0;
                setResult("HEN GAP LAI!", String("Gui: ") + fmtDur(dur), String("Phi: ") + fmtMoney(fee), OPEN_TIME_MS);
                autoUntil[gate] = millis() + OPEN_TIME_MS;
                beep(1, 200, 0);
            }
        } else {
            // Thẻ bị từ chối
            if (code == 3) {
                setResult("BAI DA DAY", String("The ") + uid, "Xin quay lai sau", OPEN_TIME_MS);
            } else if (code == 4) {
                setResult("THE DA TRONG BAI", String("The ") + uid, "Quet o cong RA", OPEN_TIME_MS);
            } else if (code == 5) {
                setResult("THE CHUA VAO BAI", String("The ") + uid, "Khong the ra", OPEN_TIME_MS);
            } else if (code == 6) {
                uint32_t fee = doc["total_fee"] | 0;
                uint32_t bal = doc["balance"] | 0;
                setResult("KHONG DU TIEN!", String("Phi: ") + fmtMoney(fee), String("Vi: ") + fmtMoney(bal), OPEN_TIME_MS);
            } else if (code == 7) {
                setResult("THE CHUA CAP!", String("The ") + uid, "Chua dang ky khach", OPEN_TIME_MS);
            } else {
                setResult("TU CHOI THE!", String("The ") + uid, String("Ma loi: ") + String(code), OPEN_TIME_MS);
            }
            beep(3, 80, 80);
        }
        updateGates();
        drawScreen();
    }
    // 2. Lệnh điều khiển Barrier từ Web Dashboard
    else if (strcmp(topic, "parking/barrier/control") == 0) {
        int gate = (doc["gate"] | 1) - 1;
        const char* cmd = doc["command"] | "";
        Serial.printf("[WEB COMMAND] Nhan lenh Barrier: Cong %d => %s\n", gate + 1, cmd);

        if (gate >= 0 && gate < 2) {
            if (strcmp(cmd, "auto") == 0) {
                // Mo 5s roi tu dong dong (nut "Mo 5s" tren web)
                manual[gate] = false;
                autoUntil[gate] = millis() + OPEN_TIME_MS;
                isOpen[gate] = true;
                servoWrite(servoPin[gate], ANGLE_OPEN);
                Serial.printf(">> MO TU DONG 5s: Cong %s MO, se dong luc millis=%lu\n",
                              gate == 0 ? "VAO" : "RA", autoUntil[gate]);
            } else if (strcmp(cmd, "open") == 0) {
                // Giu mo thu cong (nut "Giu Mo" tren web)
                manual[gate] = true;
                autoUntil[gate] = 0;
                isOpen[gate] = true;
                servoWrite(servoPin[gate], ANGLE_OPEN);
                Serial.printf(">> GIU MO: Cong %s MO thu cong (khong tu dong dong)\n",
                              gate == 0 ? "VAO" : "RA");
            } else if (strcmp(cmd, "close") == 0) {
                // Dong ngay lap tuc
                manual[gate] = false;
                autoUntil[gate] = 0;
                isOpen[gate] = false;
                servoWrite(servoPin[gate], ANGLE_CLOSE);
                Serial.printf(">> DONG: Cong %s DONG (Goc %d do)\n",
                              gate == 0 ? "VAO" : "RA", ANGLE_CLOSE);
            }
            updateGateLeds();
            drawScreen();
        }
    }
    // 3. Lệnh điều khiển Còi từ Web Dashboard
    else if (strcmp(topic, "parking/buzzer/control") == 0) {
        const char* state = doc["state"] | "off";
        buzzerOn = (strcmp(state, "on") == 0);
        digitalWrite(BUZZER_PIN, buzzerOn ? HIGH : LOW);
        Serial.printf("[WEB COMMAND] Coi bao dong: %s\n", state);
    }
    // 4. Đồng bộ tổng số chỗ trống chính xác từ Backend (tính cả ô đã cấp chờ xe / đặt trước / vật cản)
    else if (strcmp(topic, "parking/system/state") == 0) {
        if (doc["free_slots"].is<int>()) {
            int srvFree = doc["free_slots"];
            serverFreeSlots = constrain(srvFree, 0, 4);
            Serial.printf("[MQTT STATE] Dong bo cho trong tu Server: %d/4\n", serverFreeSlots);
        }
    }
}

// ---------------- KẾT NỐI LẠI MQTT BROKER ----------------
void reconnectMqtt() {
    if (WiFi.status() != WL_CONNECTED) return;
    if (mqttClient.connected()) return;

    static uint32_t lastAttempt = 0;
    if (millis() - lastAttempt < 2500) return;
    lastAttempt = millis();

    String clientId = "ESP32_S3_Parking_" + String((uint32_t)ESP.getEfuseMac(), HEX);
    Serial.printf("[MQTT] Dang ket noi toi Broker %s:%d...\n", SERVER_HOST, MQTT_PORT);

    if (mqttClient.connect(clientId.c_str())) {
        Serial.println("[MQTT OK] DA KET NOI BROKER THANH CONG!");
        mqttClient.subscribe("parking/rfid/result");
        mqttClient.subscribe("parking/barrier/control");
        mqttClient.subscribe("parking/buzzer/control");
        mqttClient.subscribe("parking/system/state");

        // Yeu cau Backend gui ngay so cho trong chinh xac (tinh ca o da cap / dat truoc)
        mqttClient.publish("parking/system/sync", "{\"action\":\"sync\"}");

        // Dong bo trang thai khoi tao cua ca 4 cho do ngay khi ket noi Broker
        for (int s = 0; s < 4; s++) {
            NetJob job;
            job.type = 2;
            job.slotIdx = s + 1;
            job.isOcc = occ[s];
            job.distance = dist[s] > 0 ? dist[s] : 180;
            xQueueSend(netQueue, &job, 0);
        }
    } else {
        Serial.printf("[MQTT FAILED] Loi rc=%d. Thu lai sau 2.5 giay...\n", mqttClient.state());
    }
}

// ---------------- TASK MẠNG FREERTOS (CORE 0) ----------------
void netTask(void *) {
    for (;;) {
        if (WiFi.status() == WL_CONNECTED) {
            if (!mqttClient.connected()) {
                reconnectMqtt();
            }
            mqttClient.loop();

            NetJob job;
            if (xQueueReceive(netQueue, &job, 20 / portTICK_PERIOD_MS) == pdTRUE) {
                if (mqttClient.connected()) {
                    if (job.type == 1) {
                        char payload[96];
                        snprintf(payload, sizeof(payload), "{\"uid\":\"%s\",\"gate\":%d}", job.uid, job.gate);
                        mqttClient.publish("parking/rfid/scan", payload);
                        Serial.printf("[MQTT PUB] parking/rfid/scan => %s\n", payload);
                    }
                    else if (job.type == 2) {
                        char topic[32];
                        snprintf(topic, sizeof(topic), "parking/slots/S%d", job.slotIdx);
                        char payload[64];
                        snprintf(payload, sizeof(payload), "{\"isOccupied\":%s,\"distanceCm\":%d}", job.isOcc ? "true" : "false", job.distance);
                        mqttClient.publish(topic, payload);
                        Serial.printf("[MQTT PUB] %s => %s\n", topic, payload);
                    }
                }
            }
        } else {
            vTaskDelay(500 / portTICK_PERIOD_MS);
        }
        vTaskDelay(10 / portTICK_PERIOD_MS);
    }
}

// ---------------- SETUP & LOOP ----------------
void setup() {
    Serial.begin(115200);
    delay(300);

    pinMode(PIR1_PIN, INPUT_PULLDOWN);
    pinMode(PIR2_PIN, INPUT_PULLDOWN);
    pinMode(BUZZER_PIN, OUTPUT); digitalWrite(BUZZER_PIN, LOW);
    pinMode(LED1_PIN, OUTPUT);
    pinMode(LED2_GREEN_PIN, OUTPUT);
    pinMode(LED2_RED_PIN, OUTPUT);

    for (int i = 0; i < 4; i++) {
        pinMode(TRIG[i], OUTPUT); digitalWrite(TRIG[i], LOW);
        pinMode(ECHO[i], INPUT);
        pinMode(SLOTLED[i], OUTPUT);
        updateSlotLed(i);
    }
    updateGateLeds();

    u8g2.begin();
    ledcAttach(SERVO1_PIN, SERVO_FREQ, SERVO_BITS);
    ledcAttach(SERVO2_PIN, SERVO_FREQ, SERVO_BITS);
    servoWrite(SERVO1_PIN, ANGLE_CLOSE);
    servoWrite(SERVO2_PIN, ANGLE_CLOSE);

    pinMode(RFID_SS1, OUTPUT); digitalWrite(RFID_SS1, HIGH);
    pinMode(RFID_SS2, OUTPUT); digitalWrite(RFID_SS2, HIGH);
    SPI.begin(RFID_SCK, RFID_MISO, RFID_MOSI);
    ensureRfid(0); ensureRfid(1);

    setResult("DANG KET NOI...", "WiFi & MQTT", "", 10000);
    drawScreen();

    // Kết nối WiFi
    WiFi.mode(WIFI_STA);
    WiFi.setSleep(WIFI_PS_NONE); // Khong sleep de WiFi luon on dinh toi da
    WiFi.begin(WIFI_SSID, WIFI_PASS);

    Serial.print("Đang kết nối WiFi");
    for (int i = 0; i < 20 && WiFi.status() != WL_CONNECTED; i++) {
        delay(500);
        Serial.print(".");
    }

    if (WiFi.status() == WL_CONNECTED) {
        Serial.printf("\n[WIFI OK] IP ESP32: %s\n", WiFi.localIP().toString().c_str());
        Serial.printf("[TARGET MQTT BROKER] %s:%d\n", SERVER_HOST, MQTT_PORT);
    } else {
        Serial.println("\n[WIFI ERROR] Không kết nối được WiFi!");
    }

    IPAddress brokerIp;
    if (brokerIp.fromString(SERVER_HOST)) {
        mqttClient.setServer(brokerIp, MQTT_PORT);
        Serial.printf("[MQTT CONFIG] Da gan Server IP truc tiep: %s:%d (Khong qua DNS)\n", brokerIp.toString().c_str(), MQTT_PORT);
    } else {
        mqttClient.setServer(SERVER_HOST, MQTT_PORT);
    }
    mqttClient.setCallback(mqttCallback);
    mqttClient.setBufferSize(1024);

    netQueue = xQueueCreate(16, sizeof(NetJob));
    xTaskCreatePinnedToCore(netTask, "net_task", 4096, NULL, 1, NULL, 0);

    scan[0] = scan[1] = true;
    rfidPower(0, true);
    rfidPower(1, true);
    isStandby = false;
    stayAwakeUntil = millis() + AWAKE_MS;
    resultUntil = 0;
    lastPirTrigger = 0;
    Serial.println(">>> HỆ THỐNG MQTT REALTIME SẴN SÀNG.");
    Serial.println(">>> Chế độ Smart Standby: Sẽ tự động tắt OLED và RFID sau 1 phút nếu không có xe qua PIR.");
}

void loop() {
    // 1. Đọc và lọc nhiễu 2 cảm biến PIR (Cổng Vào: PIN 6, Cổng Ra: PIN 7)
    static uint32_t p1LastChange = 0, p2LastChange = 0;
    static bool p1State = false, p2State = false;
    static bool lastP1 = false, lastP2 = false;

    bool rawP1 = (digitalRead(PIR1_PIN) == HIGH);
    bool rawP2 = (digitalRead(PIR2_PIN) == HIGH);
    uint32_t now = millis();

    // In chẩn đoán thời gian thực mỗi 1 giây để theo dõi trực quan trên Serial Monitor
    static uint32_t lastDiag = 0;
    if (now - lastDiag >= 1000) {
        lastDiag = now;
        Serial.printf("[PIR MONITOR] Cong VAO (Pin %d): %d | Cong RA (Pin %d): %d | Trang thai: %s\n",
                      PIR1_PIN, rawP1 ? 1 : 0, PIR2_PIN, rawP2 ? 1 : 0,
                      isStandby ? "DANG NGU (Standby)" : "DANG THUC (Awake)");
    }

    // Debounce 25ms cho PIR 1
    if (rawP1 != p1State) {
        if (p1LastChange == 0) p1LastChange = now;
        if (now - p1LastChange >= 25) {
            p1State = rawP1;
            p1LastChange = 0;
            Serial.printf("[PIR EVENT] PIR1 (Vao - Pin %d): %d\n", PIR1_PIN, p1State ? 1 : 0);
        }
    } else {
        p1LastChange = 0;
    }

    // Debounce 25ms cho PIR 2
    if (rawP2 != p2State) {
        if (p2LastChange == 0) p2LastChange = now;
        if (now - p2LastChange >= 25) {
            p2State = rawP2;
            p2LastChange = 0;
            Serial.printf("[PIR EVENT] PIR2 (Ra - Pin %d): %d\n", PIR2_PIN, p2State ? 1 : 0);
        }
    } else {
        p2LastChange = 0;
    }

    bool p1Rise = (p1State && !lastP1);
    bool p2Rise = (p2State && !lastP2);
    lastP1 = p1State;
    lastP2 = p2State;

    // Chỉ đánh thức khi có sườn lên (chuyển từ 0 lên 1: có xe mới tới quơ qua PIR)
    bool triggerP1 = p1Rise;
    bool triggerP2 = p2Rise;

    if (triggerP1 || triggerP2) {
        if (isStandby) {
            // Đánh thức ngoại vi ngay lập tức khi phát hiện xe
            isStandby = false;
            oledPower(true);
            rfidPower(0, true);
            rfidPower(1, true);
            Serial.printf("\n>>> [WAKEUP] Cảm biến PIR %s phát hiện xe! Đánh thức ngoại vi trong 60 giây...\n",
                          (triggerP1 && triggerP2) ? "1 & 2" : (triggerP1 ? "1 (Cổng VÀO)" : "2 (Cổng RA)"));
        }
        if (triggerP1) lastPirTrigger = 1;
        if (triggerP2) lastPirTrigger = 2;

        // Bắt đầu đếm 60s từ thời điểm phát hiện xe
        stayAwakeUntil = millis() + AWAKE_MS;
    }

    // 2. Kiểm tra xem có barrier đang mở hoặc thông báo thẻ đang hiển thị không
    bool anyBarrierActive = isOpen[0] || isOpen[1] || manual[0] || manual[1] ||
                            (autoUntil[0] > 0 && millis() < autoUntil[0]) ||
                            (autoUntil[1] > 0 && millis() < autoUntil[1]);
    bool resultActive = (resultUntil > 0 && millis() < resultUntil);

    static bool lastBarrierActive = false;
    if (lastBarrierActive && !anyBarrierActive) {
        // Khi vừa hạ đóng Barrier xong -> cho thêm 60 giây để xe chạy qua hẳn
        stayAwakeUntil = millis() + AWAKE_MS;
    }
    lastBarrierActive = anyBarrierActive;

    // 3. Xử lý trạng thái Standby (ngủ ngoại vi sau 1 phút không có hoạt động)
    if (!isStandby) {
        // Chỉ vào Standby khi đã hết 60s VÀ không có barrier nào đang mở / còi / thẻ đang xử lý
        if (millis() >= stayAwakeUntil && !anyBarrierActive && !resultActive && !buzzerOn) {
            isStandby = true;
            lastPirTrigger = 0;
            oledPower(false);      // Tắt màn hình OLED để bảo vệ màn hình và tiết kiệm điện
            rfidPower(0, false);   // Tắt phát sóng RF & dừng quét RFID 1
            rfidPower(1, false);   // Tắt phát sóng RF & dừng quét RFID 2
            Serial.println("\n========================================================");
            Serial.println(">>> [SMART STANDBY] Không có chuyển động qua PIR sau 1 phút.");
            Serial.println(">>> Ngoại vi (OLED & 2x RFID) đã vào chế độ ngủ tiết kiệm điện.");
            Serial.println(">>> Core 0 (WiFi & MQTT) vẫn Online 100% liên tục không ngắt.");
            Serial.println(">>> Hệ thống sẵn sàng đánh thức ngay khi có xe đi qua PIR!");
            Serial.println("========================================================\n");
        }
    }

    // 4. Quét thẻ RFID khi hệ thống đang thức
    if (!isStandby) {
        handleCard(0);
        handleCard(1);
    }

    // 5. Cảm biến siêu âm HC-SR04 đo chỗ đỗ và gửi MQTT lên Web liên tục
    sensorStep();

    // 6. Vẽ màn hình OLED định kỳ (nếu đang thức)
    if (!isStandby && (millis() - lastDraw >= 250)) {
        lastDraw = millis();
        drawScreen();
    }

    // 7. Cập nhật Barrier và Còi
    updateGates();
    digitalWrite(BUZZER_PIN, buzzerOn ? HIGH : LOW);
    delay(10);
}
