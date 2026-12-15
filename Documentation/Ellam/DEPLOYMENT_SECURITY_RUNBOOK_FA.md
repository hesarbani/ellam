# راهنمای استقرار، امنیت و نگهداری اعلام

این راهنما استقرار Windows Server پشت reverse proxy را پوشش می‌دهد. استقرار تا وقتی همهٔ کنترل‌های پیش‌نیاز و آزمون بازیابی انجام نشده‌اند، production-ready تلقی نمی‌شود.

## پیش‌نیازهای Production

- از Windows Server پشتیبانی‌شده و runtime میزبانی ASP.NET Core مطابق target پروژه استفاده کنید؛ .NET 9 پیش از استقرار عمومی باید به نسخهٔ LTS پشتیبانی‌شده ارتقا یابد.
- API و Next.js را پشت reverse proxy با گواهی TLS معتبر قرار دهید. proxy باید HTTP را به HTTPS هدایت کند و API را فقط از شبکهٔ proxy در دسترس بگذارد. برنامه در خارج Development درخواست غیر HTTPS را رد می‌کند؛ در TLS termination، proxy باید HTTPS را تا Kestrel حفظ کند یا یک راهکار forwarded-header محدود به proxyهای مشخص پیاده شود. اعتماد به `X-Forwarded-*` عمومی ممنوع است.
- تنظیمات لازم API را از secret store یا متغیرهای محیطی سرویس بارگذاری کنید: `ConnectionStrings__Ellam` با `Encrypt=True;TrustServerCertificate=False`، `Jwt__Key` با حداقل ۳۲ بایت تصادفی، `Frontend__Origin` دقیقاً برابر origin HTTPS فرانت، `ASPNETCORE_ENVIRONMENT=Production`، `AiSettings__Directory` مسیر مطلق پایدار و `ForwardedHeaders__KnownProxies__0` با IP دقیق proxy TLS. API فقط یک hop و IPهای اعلام‌شده را برای `X-Forwarded-For` و `X-Forwarded-Proto` می‌پذیرد؛ proxy باید headerهای ورودی کاربر را پاک/بازنویسی و هر دو header را ارسال کند. دسترسی مستقیم به Kestrel را با firewall ببندید.
- `AiSettings__Directory` و پروفایل Windows سرویس باید پس از restart/تعویض نسخه پایدار بمانند. کلیدهای AI و token منابع با DPAPI `CurrentUser` رمز می‌شوند؛ اجرای برنامه با حساب Windows دیگر، پروفایل unload شده یا انتقال ciphertext به ماشین دیگر امکان رمزگشایی را از بین می‌برد. فقط حساب سرویس مجاز به خواندن/نوشتن پوشه باشد.
- حساب سرویس حداقل مجوز لازم را داشته باشد. SQL login/Windows identity فقط مجوزهای لازم برنامه و migration کنترل‌شده را داشته باشد؛ دسترسی `sysadmin` به runtime ندهید. migrationها را با هویت استقرار جداگانه و پس از backup اعمال کنید.
- تنظیم bootstrap فقط برای ایجاد اولیه مالک Production است؛ secret آن را پس از اجرا از محیط/secret store حذف و دسترسی مالک را جداگانه تأیید کنید. Swagger در Production فعال نمی‌شود.

## استقرار و rollback

1. artifact نسخه‌دار از commit مشخص بسازید؛ `dotnet publish -c Release` برای API و `npm ci; npm run build` برای Next.js. فایل‌های `.env*`، appsettings حاوی secret، log، دیتابیس و DPAPI ciphertext را وارد artifact نکنید.
2. ابتدا backup سازگار و تأییدشده بسازید. تغییر schema را با حساب استقرار مجاز اعمال کنید؛ migration خودکار در شروع Production انجام نمی‌شود.
3. API و UI را با حساب سرویس اجرا کنید؛ UI با Node.js پشتیبانی‌شده و `npm run start` اجرا شود. مقصد سلامت را از reverse proxy فقط به health API محدود کنید.
4. `/health/live` باید 200 بدهد؛ `/health/ready` فقط وقتی SQL قابل اتصال است و migration معوق وجود ندارد 200 می‌دهد. هر دو endpoint دادهٔ حساس برنمی‌گردانند.
5. قبل از بازگشایی ترافیک، ورود، مجوز role، CORS، cookie امن، خواندن secretهای رمز‌شده، workerها و یک جریان sandbox را بررسی کنید. sandbox پیام واقعی ارسال نمی‌کند.
6. اگر readiness یا آزمون دود ناموفق بود، ترافیک را به نسخه قبلی برگردانید. rollback دیتابیس فقط با آزمون restore و ارزیابی سازگاری migration انجام شود؛ backup را مستقیماً روی پایگاه جاری restore نکنید.

## Backup و آزمون بازیابی

اسکریپت `ops/Backup-EllamDatabase.ps1` یک backup فشردهٔ copy-only با checksum می‌سازد و `RESTORE VERIFYONLY` را اجرا می‌کند. مسیر مقصد باید روی volume محدودشده و رمزگذاری‌شده باشد و نسخهٔ دوم طبق سیاست سازمان به محل جداگانه منتقل شود.

نمونهٔ اجرای backup:

```powershell
.\ops\Backup-EllamDatabase.ps1 -Server 'SQL01' -Database 'Ellam' -BackupDirectory 'E:\EllamBackups'
```

برای SQL authentication، `ELLAM_SQL_USER` و `ELLAM_SQL_PASSWORD` را فقط در secret store/محیط امن فرایند قرار دهید؛ اسکریپت رمز را موقتاً از متغیر `SQLCMDPASSWORD` می‌خواند و آن را به آرگومان command line نمی‌فرستد. در حالت Windows Integrated، اسکریپت با هویت جاری اجرا می‌شود.

برای تمرین restore، از یک backup تاییدشده و نام مقصد تازه با پیشوند `EllamRestore_` استفاده کنید. اسکریپت مقصد Production را مسدود می‌کند و `-ConfirmRestore` را لازم دارد:

```powershell
.\ops\Restore-EllamDatabase.ps1 -Server 'SQL01' -BackupFile 'E:\EllamBackups\Ellam-YYYYMMDD-HHMMSS.bak' -TargetDatabase 'EllamRestore_Drill' -ConfirmRestore -WhatIf
```

پس از بازبینی مقصد و حذف `-WhatIf`، restore انجام می‌شود. سپس API staging را به دیتابیس بازیابی‌شده وصل کنید و readiness، شمار رکوردهای کلیدی، فایل‌های ضمیمه و secretهای DPAPI را جداگانه بررسی کنید. backup SQL شامل پوشهٔ secretها و فایل‌های بارگذاری‌شده نیست؛ آن‌ها باید با ACL محدود، backup رمزگذاری‌شده و آزمون بازیابی مستقل داشته باشند. مدت نگهداشت، RPO و RTO باید توسط مالک سرویس تعیین و آزموده شوند.

## پایش، رخداد و نگهداری

- لاگ stdout را به جمع‌آورندهٔ محافظت‌شده بفرستید؛ access token، cookie، رمز، کلید AI، headerهای Authorization و متن/اطلاعات تماس را ثبت نکنید. دسترسی و مدت نگهداشت logها محدود باشد.
- برای API، UI، SQL، فضای دیسک، صف کار، نرخ خطا/429، backup و انقضای TLS هشدار تعریف کنید. endpointهای health را از دسترسی عمومی محدود کنید.
- برای رخداد امنیتی: دسترسی ورودی را محدود کنید، نشست‌های کاربر مشکوک را revoke کنید، کلیدهای JWT/provider افشاشده را rotate کنید، audit و logها را حفظ کنید و سلامت/restore را قبل از بازگشایی بررسی کنید.
- ماهانه patchهای Windows, .NET, Node.js و وابستگی‌ها را ارزیابی کنید؛ پیش از ارتقای dependency، build/lint و آزمون‌های پروژه اجرا شوند. .NET 9 خارج از پشتیبانی باید برنامهٔ ارتقا به LTS پشتیبانی‌شده داشته باشد.
- ماهانه restore آزمایشی در staging و حداقل فصلی تمرین بازیابی کامل سرویس/فایل‌ها انجام دهید؛ تاریخ، نسخهٔ backup، زمان بازیابی و نتیجه ثبت شوند.

## وضعیت فعلی

کد startup برای Production، SQL رمزگذاری‌شده با اعتبارسنجی گواهی، origin دقیق HTTPS، JWT قوی، مسیر پایدار DPAPI و IPهای دقیق proxy را الزام می‌کند؛ middleware فقط headerهای X-Forwarded استاندارد از proxy مورد اعتماد را اعمال می‌کند و سپس HTTP مستقیم را رد می‌کند. API و Next.js هدرهای امنیتی تنظیم دارند. اسکریپت‌های backup/restore و health موجودند. اما استقرار Windows Service/IIS، proxy/TLS، secret store، پایش، backup زمان‌بندی‌شده و restore واقعی در این محیط اجرا/تأیید نشده‌اند؛ بنابراین تکمیل عملیاتی به آزمون در سرور مقصد و تصمیم سازمان دربارهٔ RPO/RTO وابسته است. .NET 9 از پشتیبانی خارج شده و باید قبل از Production به .NET 10 LTS ارتقا یابد.
