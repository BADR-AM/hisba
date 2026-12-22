# خارطة طريق تطوير نظام حِسبة (`ROADMAP.md`)

هذا المستند يضم قائمة المهام التقنية الكاملة لمشروع **حِسبة (`BADR-AM/hisba`)** مرتّبة حسب الإصدارات والأولوية.

---

## ✅ المرحلة الأولى: `v1.4.0` — الاستقرار، البيانات، والأمان (منفّذة)

- [x] **#1 تفعيل `SQLite WAL Mode` والانتقال إلى `EF Core Migrations`** (`P0 | database`)
  - تفعيل `PRAGMA journal_mode=WAL;` و`PRAGMA busy_timeout=5000;` عند كل اتصال عبر `SqliteWalInterceptor`.
  - إنشاء Baseline Migration (`Migrations/20261208162712_InitialBaseline.cs`) مع ترحيل قواعد بيانات `v1.0`–`v1.3.0` بسلاسة.
  - أخذ نسخة احتياطية تلقائية في `DatabaseInitializer` قبل تطبيق `Database.MigrateAsync()`.
- [x] **#2 تأمين `LocalSyncServerService` برمز جلسة مؤقت** (`P0 | security`)
  - توليد `SessionToken` عشوائي (32 بايت) عند التشغيل مع زر «تحديث الرمز» لإبطال الجلسات القديمة وتحديث الـ QR.
  - تضمين الرمز داخل رابط الـ QR (`/hisba-sync?token=...`) وإلزام هيدر `X-Hisba-Token` على جميع نقاط `/api/*` (والـ Query/Header على `/ws` و`/hisba-sync`) وإرجاع `401 Unauthorized` عند غيابه.
- [x] **#3 تشفير مفاتيح API والأسرار عبر `Windows DPAPI`** (`P0 | security`)
  - إنشاء `SecretProtectionService` باستخدام `ProtectedData.Protect` / `Unprotect` بنطاق `DataProtectionScope.CurrentUser`.
  - فك التشفير في الذاكرة فقط عند استدعاء `GeminiInvoiceScannerService` وترحيل المفاتيح النصية القديمة تلقائياً بصمت.
- [x] **#4 توسيع اختبارات الوحدات ونظام النسخ الاحتياطي التلقائي** (`P1 | reliability, tests`)
  - الاحتفاظ بآخر 14 نسخة احتياطية وتفعيل النسخ عند الإغلاق وتقفيل الدورة + دعم مجلد نسخ ثانوي (OneDrive / Google Drive / فلاشة).
  - تغطية حالات الجرد الفعلي (عجز/زيادة)، أنماط التسعير الثلاثة (`UnitBased`, `DirectPrice`, `ConsumableZero`)، تأثير الهالك (`WasteOrDamage`)، التزامن، الأمان، والتشفير في `BuffetManager.Tests`.

---

## ✅ المرحلة الثانية: `v1.5.0` — تحسين تجربة المستخدم وسرعة التشغيل اليومي (منفّذة)

- [x] **#5 إدخال فواتير وتسويات سريعة بلوحة المفاتيح (`Keyboard-First`)** (`P1 | ux, speed`)
  - اختصارات عامة (`F2` فاتورة جديدة، `F3` التقفيل الليلي، `Ctrl+S` حفظ، `Esc` إلغاء، `Del` حذف سطر) محمية من العمل أثناء فتح النوافذ المنبثقة.
  - `AutoSuggestBox` متسامح مع الفروق الإملائية العربية (`أ/إ/آ`، `ة/ه`، `ى/ي`) + `EnterKeyTraversalBehavior` للتنقل وإضافة السطور + شريط التلميحات.
- [x] **#6 شاشة مراجعة `Split-View` لماسح Gemini وطابور العمل دون إنترنت** (`P1 | ai, offline, ux`)
  - كيان `PendingScanJob` وخدمة `OfflineScanQueueService` لحفظ الصور محلياً وإعادة المحاولة التلقائية كل 60 ثانية وحذف الصور المكتملة الأقدم من 30 يوماً.
  - `InvoiceScanReviewDialog` (عارض صورة بـ Zoom/Pan/Rotate + جدول بنود بتظليل كهرماني للمراجعة + ربط/إنشاء صنف بالكتالوج + تنبيه فارق الإجمالي).
- [x] **#7 تحويل `DashboardView` إلى لوحة تحكم تنفيذية بالتنبيهات** (`P1 | alerts, dashboard`)
  - `DashboardAlert` و`AccountingService.GetActiveAlertsAsync` لمتابعة وارد الموبايل، التسويات المفقودة، نسبة الهالك، وسقف الجمعية.
  - بطاقات `InfoBar` قابلة للطي وتحديث فوري عبر `WeakReferenceMessenger` وانتقال مباشر للشاشة والتبويب المستهدف.
- [x] **#8 معالج الإعداد الأولي عند أول تشغيل (`Onboarding`)** (`P1 | onboarding, setup`)
  - `OnboardingWindow` من 3 خطوات (الهوية والنسخ، أول دورة وأرصدتها، Gemini/8080) مع حفظ ذري في Transaction واحدة في الخطوة الأخيرة.

---

## ✅ المرحلة الثالثة: `v1.6.0` — التحليل، التوسع للموبايل (PWA)، والشراء الذكي (منفّذة)

- [x] **#9 مقارنة الدورات (`Cycle-over-Cycle`)** (`P1 | analytics, reports`)
  - مقارنة الإيرادات، صافي الأرباح، المتوسطات اليومية العادلة، نسب الهالك، وفروقات التصنيفات بين الدورات مع تقارير PDF وExcel.
- [x] **#10 ترقية `/hisba-sync` إلى تطبيق ويب تقدمي (`PWA`) للموبايل** (`P1 | mobile, pwa, sync`)
  - إضافة `manifest.json` و`sw.js` و3 شاشات ميدانية (تصوير فاتورة، جرد سريع، ملخص اليوم) ونقاط النهاية المؤمّنة `/api/catalog` و`/api/sync/invoice-photo` و`/api/sync/audit-draft`.
- [x] **#11 مقترح الشراء الذكي** (`P1 | ai, purchasing`)
  - حساب كميات طلبية الجمعية عبر `DemandForecastService` استناداً لآخر 2–3 دورات مغلقة مع تنبيهات الأصناف عالية الهالك وتصدير PDF/Excel.

---

## ✅ المرحلة الرابعة: `v2.0.0` — الحوكمة، إعادة الهيكلة، والأتمتة الكاملة (منفّذة)

- [x] **#12 سجل التدقيق غير القابل للتعديل (`AuditLog`)** (`P2 | security, audit`)
  - إضافة كيان `AuditLog` وجدول `AuditLogs` (Migration `AddV200AuditLog`) محمياً على مستويين: EF Core (`EnforceAuditImmutability`) ومشغّلات SQLite (`trg_AuditLogs_PreventUpdate` و`trg_AuditLogs_PreventDelete`).
  - توثيق العمليات المالية والإدارية والأمنية تلقائياً عبر `BuffetDbContext` و`AuditLogService` (مع حجب الأسرار `***` وتجنّب ضجيج إعادة الحساب) وشاشة عرض وفلترة في الإعدادات.
- [x] **#13 تفكيك `Entities.cs` و `AccountingService.cs` إلى وحدات نطاق مستقلة** (`P2 | architecture, maintainability`)
  - تفكيك `Entities.cs` إلى `CatalogEntities.cs` و`CycleAndSettlementEntities.cs` و`InvoiceAndReturnEntities.cs` و`SystemAndAuditEntities.cs`، وتفكيك `DTOs.cs` إلى ملفات نطاق تحت `Services/Dtos/`.
  - تفكيك `AccountingService.cs` إلى `CoreLedgerService` و`FinancialReportingService` و`ExecutiveAlertService` و`AuditLogService` مع واجهة `AccountingService` المتوافقة.
- [x] **#14 دمج `Velopack` مع `GitHub Actions`** (`P2 | devops, packaging`)
  - دمج `VelopackApp.Build().Run()` في `Program.cs` وخدمة `AppUpdateService` للتحديث التلقائي من GitHub Releases، وأتمتة إصدار `vpk pack` مع المثبت العربي `Inno Setup` في `.github/workflows/ci-release.yml`.

---

## ✅ المرحلة الخامسة: `v3.2.0` — صقل تجربة المستخدم والتدفق التشغيلي (منفّذة)

- [x] **#15 الطي التلقائي للقائمة الجانبية:** التحول التلقائي لوضع الأيقونات المدمج (`68px`) تحت عرض `1366px` مع تلميحات الاختصارات.
- [x] **#16 تنظيف كثافة الجداول (`InvoicesView` و`DailySettlementView`):** تقليص الأعمدة، دمج خلية المورد والبيان، ونقل الإجراءات الثانوية لقائمة `⋯` لتجربة سلسة على `1280×720`.
- [x] **#17 تخفيف لوحة التحكم (`DashboardView`):** نقل بطاقة `MobileSyncBox` (QR والخادم) إلى Flyout تفاعلي من شارة الحالة العلوية وإبراز صندوق الوارد وآخر الحركات.
- [x] **#18 الإدخال المتتالي للفواتير (`Ctrl+Shift+S`):** إضافة خيار «حفظ وإضافة أخرى» في `InvoiceWizardDialog` مع الاحتفاظ بآخر سياق إدخال.
- [x] **#19 فصل الدورات والجرد عن إعدادات النظام:** تخصيص شاشة «الدورات والجرد» (`F7` — `CyclesView`) وتنظيم الإعدادات (`F12` — `SettingsView`) بقائمة رأسية من 5 أقسام (`Settings Rail`).
- [x] **#20 تفكيك نظام التصميم وحالات الفراغ:** تقسيم `AppTheme.xaml` إلى `Colors.Dark/Light` و`Typography` و`Controls`، وإضافة `EmptyStateControl` موحد.
- [x] **#21 لوحة الأوامر السريعة (`Ctrl+K`):** شريط أوامر وتنقل وبحث فوري بلوحة المفاتيح عبر `CommandPaletteDialog`.

---

## ✅ المرحلة السادسة (`v3.3.0`) — السرعة الميدانية والباركود والطباعة والتحليلات (منفّذة)

- [x] **#22 منظومة الباركود المتكاملة (`ZXing.Net` + `HisbaPwa` + USB):** عمود `Barcode` في الكتالوج، قارئ USB وملصقات PDF، ومسح باركود عبر صورة الموبايل في الـ PWA ونقاط `/api/catalog/by-barcode/{code}` و`bind-barcode`.
- [x] **#23 رسوم تطور الأسعار والمقارنات (`ScottPlot.WPF`):** Sparklines داخل لوحة تفاصيل الصنف بـ `CatalogView` ورسوم مقارنة الدورات التفاعلية وتصدير PNG في `ReportsView`.
- [x] **#24 الطباعة الحرارية المباشرة (`ESC-POS-.NET`):** خدمة `ThermalPrintService` لمقاسي `58mm`/`80mm` عبر `SkiaSharp` ودعم USB/Serial/Network `9100`.
- [x] **#25 الصياغة العربية الزمنية (`Humanizer.Core.ar`):** عرض التوقيت النسبي العربي بأرقام `0-9` في سجل التدقيق والتنبيهات وآخر الحركات.

---

## ✅ المرحلة السابعة (`v3.4.0`) — «عقل حِسبة» (`CycleIntelligenceEngine`) والبحث الفائق (منفّذة)

- [x] **#26 عقل حِسبة (`CycleIntelligenceEngine` — `MathNet.Numerics`):**
  - `CycleRhythmProfiler` (منحنى الدورة التاريخي ومعاملات أيام الأسبوع).
  - `CyclePacingService` + `SafeLandingMode` (توقع نهاية الدورة ووضع التصفية الآمنة في `DemandForecastService`).
  - `PatternAndAnomalyDetector` + `GameyaCashOptimizer` (الزحف السعري، شذوذ الكاش، بصمة الهالك المتكرر، وأفضل سداد آمن للجمعية).
  - `DailyDecisionBrief` (أهم 3 قرارات يومية في `DashboardView`) و`WhatIfSimulatorService` (محاكاة الأثر الفوري + `ScottPlot`).
- [x] **#27 البحث الفائق والمطابقة الذكية (`SQLite FTS5 + Fuzzy`):** فهرس `CatalogFts` مع المرادفات لتسريع `Ctrl+K` ومطابقة بنود الفواتير.

---

## ✅ المرحلة الثامنة (`v4.0.0` – `v4.1.0`) — الذكاء الاصطناعي الأوفلاين والصلابة الشاملة (منفّذة)

- [x] **مدير النماذج الاختيارية (`ModelManagerService`):** تنزيل النماذج الاختيارية في `%LocalAppData%\Hisba\Models\` لإبقاء المثبّت الأساسي خفيفاً.
- [x] **#28 محرك OCR أوفلاين احتياطي (`LocalOcrInvoiceService` + Ollama Vision):** بديل طوارئ للفواتير المطبوعة عند انقطاع الإنترنت.
- [x] **#29 المساعد المالي المحلي (`OllamaSharp`):** لوحة «اسأل حِسبة» بأدوات قراءة فقط (`Read-Only Tools`) + خيار Vision Fallback.
- [x] **#30 الإدخال الصوتي العربي الأوفلاين (`Whisper.net`):** إملاء الفواتير والجرد كمسودة للمراجعة قبل الحفظ.
- [x] **#31 حزمة الصلابة والأمان وتقليص الحزمة (`v4.1.0`):** عزل `IServiceScope`، `IDialogService`، معاملات `BEGIN IMMEDIATE`، تأمين خادم الموبايل وفحص `SHA256SUMS.txt`، إزالة المرفقات غير المستخدمة وتوسيع الاختبارات (`BuffetManager.Tests` + `BuffetManager.App.Tests`).
