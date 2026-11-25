# Bluetooth Battery Tray · แบตบลูทูธในถาดระบบ

แอป Windows ตัวเล็กที่โชว์แบตเตอรี่ของหูฟังบลูทูธไว้ในถาดระบบ (ข้างนาฬิกา) พร้อมแจ้งเตือนเมื่อแบตต่ำ ไม่ต้องเปิด Settings ทุกครั้ง
A tiny Windows app that shows the battery of your Bluetooth headphones in the system tray and warns you when it runs low.

| 100% | 35% (เตือนที่ ≤ 40) | 15% | ไม่มีค่า · no reading |
|---|---|---|---|
| ![100](docs/icon-100.png) | ![35](docs/icon-35.png) | ![15](docs/icon-15.png) | ![none](docs/icon-none.png) |

ไอคอนแสดงเปอร์เซ็นต์ของอุปกรณ์ที่ **แบตต่ำที่สุด** เขียว = ปกติ · ส้ม = ≤ 40% · แดง = ≤ 20% · เทา = ไม่มีอุปกรณ์ที่รายงานแบต
The icon shows the **lowest** battery: green is fine, amber ≤ 40%, red ≤ 20%, grey when no device reports one.

## ภาษาไทย

### ทำอะไรได้
- ชี้เมาส์ที่ไอคอนเพื่อดูแบตทุกอุปกรณ์ หรือคลิกเพื่อเปิดรายการ (ชื่ออุปกรณ์ + เปอร์เซ็นต์)
- แจ้งเตือนเมื่อแบตเหลือ 40% หรือต่ำกว่า (ปรับได้ด้วย `--alert 25`) เตือนครั้งเดียวต่ออุปกรณ์ จนกว่าจะชาร์จเกิน 45% หรือหลุดการเชื่อมต่อ
- อัปเดตทุก 30 วินาที ใช้หน่วยความจำประมาณ 30 MB
- เมนู: รีเฟรชตอนนี้ · เปิดตอนเริ่ม Windows (ติ๊กเองเท่านั้น ไม่เปิดให้เอง) · ออก
- ข้อความเป็นภาษาไทยถ้า Windows ตั้งเป็นไทย ไม่งั้นเป็นอังกฤษ
- ไม่ส่งข้อมูลออกอินเทอร์เน็ต ไม่ต้องใช้บัญชี

### ทำงานยังไง
Windows เก็บเปอร์เซ็นต์แบตของอุปกรณ์บลูทูธที่รายงานแบตไว้แล้ว (ตัวเลขเดียวกับหน้า Settings > Bluetooth & devices) แอปนี้อ่านค่านั้นผ่าน Configuration Manager API ของ Windows ไม่ต้องใช้ไดรเวอร์หรือสิทธิ์แอดมิน

### ข้อจำกัด (ซื่อตรง)
- **อ่านได้เฉพาะอุปกรณ์ที่ Windows เห็นแบต** ถ้าหน้า Settings ไม่แสดงแบตของอุปกรณ์ แอปนี้ก็อ่านไม่ได้เช่นกัน
- เมาส์/หูฟังที่ใช้ตัวรับ USB 2.4GHz ของยี่ห้อเอง (เช่น Logitech, Razer, Fantech) มักไม่ผ่านบลูทูธ จึงอ่านไม่ได้ ต้องใช้โปรโตคอลของแต่ละยี่ห้อ
- อุปกรณ์ที่จับคู่ไว้แต่ยังไม่เชื่อมต่อ จะแสดงว่า "ไม่ได้เชื่อมต่อ" ไม่ใช่ 0%

### สถานะการทดสอบ
ทดสอบบน Windows 11 กับอุปกรณ์จริง 1 ตัว (หูฟังบลูทูธแบบ Classic) ตัวเลขตรงกับหน้า Settings
**ยังไม่ได้ทดสอบ:** อุปกรณ์ Bluetooth LE (เมาส์/คีย์บอร์ดบลูทูธ LE) โค้ดมีรองรับแต่ไม่เคยรันกับของจริง, การแจ้งเตือนแบตต่ำบนหน้าจอจริง, การใช้งานต่อเนื่องหลายวัน, Windows 10

### ติดตั้ง
ไม่ต้องติดตั้ง SDK ใช้คอมไพเลอร์ C# ที่มากับ Windows อยู่แล้ว
```
build.cmd
bin\BtBatteryTray.exe
```
ตรวจโดยไม่เปิดถาดระบบ: `bin\BtBatteryTray.exe --list` (พิมพ์อุปกรณ์และแบตออกมาในเทอร์มินัล)
ไฟล์ .exe ที่คอมไพล์เองไม่มีลายเซ็น Windows SmartScreen อาจเตือนถ้าส่งต่อให้คนอื่น คอมไพล์เองจากซอร์สนี้ได้เสมอ

## English

### What it does
- Hover the tray icon for every device's battery, or click it for the list (name + percent).
- Warns once per device when the battery falls to 40% or lower (`--alert 25` to change), and re-arms after it charges past 45% or disconnects.
- Refreshes every 30 seconds, about 30 MB of memory.
- Menu: Refresh now, Start with Windows (off until you tick it), Quit. Thai or English following the Windows language.
- Sends nothing over the internet. No account.

### How it works
Windows already stores a battery percentage for Bluetooth devices that report one (the number Settings > Bluetooth & devices shows). This app reads it through the Windows Configuration Manager API: no driver, no admin rights.

### Limits
- It can only read what Windows can see. If Settings shows no battery for a device, neither will this app.
- Mice and headsets on a vendor's own 2.4 GHz USB dongle (Logitech, Razer, Fantech and so on) do not go through Bluetooth and cannot be read; each brand needs its own protocol.
- A paired device that is not connected shows "not connected", not 0%.

### Tested
Windows 11, one real device (a Classic Bluetooth headset); the number matched Settings.
**Not tested:** Bluetooth LE devices (code is there, never run against real hardware), the low-battery notification on screen, multi-day running, Windows 10.

### Build
No SDK needed; it uses the C# compiler that comes with Windows.
```
build.cmd
bin\BtBatteryTray.exe
```
`bin\BtBatteryTray.exe --list` prints the devices and batteries to the terminal without starting the tray. A self-built .exe is unsigned, so SmartScreen may warn if you pass it on; always build from this source.

[MIT](LICENSE) · [noob_dev](https://github.com/coolboy450)
