# آزمون استخراج دانش

اجرای بدون آرگومان، اعتبارسنجی PNG، رد پیکربندی ناقص اسکن اجباری و مسیر و پاسخ سه ارائه‌دهندهٔ تحلیل تصویر را با پاسخ محلی بررسی می‌کند. هیچ کلید یا اتصالی به مدل لازم نیست.

```powershell
dotnet run --project EllamAPI/tests/KnowledgeExtractionChecks
```

برای آزمون واقعی OCR در ویندوز، مسیر پوشهٔ ابزارهای Poppler شامل pdfinfo و pdftotext و pdftoppm، مسیر اجرایی Tesseract و یک پوشهٔ اختصاصی برای داده‌های زبان و دو تصویر آزمایشی را مشخص کنید. این نمونه در پوشهٔ داده‌های زبان دو فایل آزمایشی می‌سازد. روی پوشهٔ جدید و با نسخهٔ کپی‌شدهٔ fas.traineddata و eng.traineddata اجرا کنید.

```powershell
Add-Type -AssemblyName System.Drawing
$bitmap = [System.Drawing.Bitmap]::new(1200,330)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$font = [System.Drawing.Font]::new("Tahoma",36)
try {
    $graphics.Clear([System.Drawing.Color]::White)
    $graphics.DrawString("محصول جدید برای فروش آماده است",$font,[System.Drawing.Brushes]::Black,110,60)
    $graphics.DrawString("این محصول برای بازار ایران است",$font,[System.Drawing.Brushes]::Black,110,145)
    $bitmap.Save((Join-Path $data "sample.png"),[System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Save((Join-Path $data "sample.jpg"),[System.Drawing.Imaging.ImageFormat]::Jpeg)
} finally {
    $graphics.Dispose()
    $font.Dispose()
    $bitmap.Dispose()
}
dotnet run --project EllamAPI/tests/KnowledgeExtractionChecks -- $popplerBin $tesseractExe $data
```

آزمون یک PDF دارای صفحهٔ متنی و صفحهٔ اسکن‌شده در حافظه می‌سازد. تشخیص عبارت انگلیسی صفحهٔ اول و دو واژهٔ فارسی در صفحهٔ دوم و فایل PNG کنترل می‌شود. این آزمون دقت همهٔ کلمات، کیفیت تصاویر پیچیده یا عملکرد مدل بینایی واقعی را نمی‌سنجد.

برای اسکن ضدبدافزار می‌توان مسیر مطلق اجرایی clamscan را در `KnowledgeExtraction:ClamScanPath` تنظیم کرد. در صورت تنظیم مسیر، فقط کد خروج صفر پذیرفته می‌شود. با `KnowledgeExtraction:RequireScan=true` نبود مسیر هم باعث رد فایل می‌شود. بدون این دو تنظیم اسکن انجام نمی‌شود. به‌روزرسانی پایگاه امضا، آزمون موتور واقعی و اجرای پردازشگر در محیط محدود به تنظیمات سرور وابسته است.
