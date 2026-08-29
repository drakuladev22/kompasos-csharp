"""Əsas sapın DONMA ölçüsü — «ağır işləyir» şikayətini rəqəmə çevirir.

──────────────────────────────────────────────────────────────────────────────
NİYƏ BU MODUL VAR
──────────────────────────────────────────────────────────────────────────────
Bu layihədə donma qüsurları TƏKRAR-TƏKRAR eyni yolla tapıldı: istifadəçi
«proqram ağır işləyir» dedi, biz jurnaldakı İKİ hadisənin vaxt fərqinə baxıb
donmanı ÇIXARIŞ yolu ilə hesabladıq (`GUI_STARTED` 0.46 s → `STARTUP_RETRY_
FAILED` 7.30 s, aradakı ~6.8 saniyə). Bu üsulun iki qüsuru var:

    * yalnız ARASINDA jurnal yazısı olan donmalar görünür — səssiz yolda
      bloklayan hər hansı əməliyyat tamamilə görünməz qalır;
    * ölçü SONRADAN, şikayətdən sonra edilir. Yəni qüsur həmişə əvvəlcə
      müştəridə üzə çıxır.

`StallMonitor` bunu tərsinə çevirir: donma BAŞ VERƏN KİMİ və ÖZÜ jurnala
düşür, üstəlik neçə millisaniyə olduğu ilə. Bir dəfə quraşdırılır və bütün
ekranlara, bütün yollara eyni anda şamil olur — hər ekran üçün ayrıca ölçü
yazmaq lazım gəlmir.

──────────────────────────────────────────────────────────────────────────────
NECƏ İŞLƏYİR — «GECİKMİŞ TAYMER» PRİNSİPİ
──────────────────────────────────────────────────────────────────────────────
`QTimer` hadisə dövrəsində işləyir. Əsas sap bloklanıbsa taymer AT ƏSA
İŞLƏMİR — o, blokdan SONRA, GECİKMƏ ilə işə düşür. Məhz bu gecikmə ölçüdür:

    gözlənilən: 500 ms      faktiki: 7300 ms      donma: 6800 ms

Yəni monitor donmanı BAŞ VERƏRKƏN görə bilmir (görsəydi, o da bloklanmış
sapda olardı) — o, donma BİTƏN kimi onu ölçür. Bu, məqsəd üçün kifayətdir:
bizə lazım olan xəbərdarlıq deyil, SÜBUTdur — hansı əməliyyat neçə saniyə
bloklayıb.

Ayrı bir sapda «canlıyam?» soruşan variant da mümkündür və o, donmanı
CANLI görərdi. Seçilmədi: ölçünün özü üçün əlavə sap və sap-arası
sinxronizasiya lazım olardı, halbuki ölçü DƏQİQLİYİ (donma 6.8 s idi, yoxsa
6.9 s) bu problemdə heç bir qərara təsir etmir. Sadə mexanizm işlək qalır,
mürəkkəbi isə öz nasazlıqlarını gətirər.

──────────────────────────────────────────────────────────────────────────────
YUXARIDAKI QƏRAR GERİ ALINDI — `MainThreadWatchdog` ƏLAVƏ EDİLDİ (DEEP-3)
──────────────────────────────────────────────────────────────────────────────
Qərarın əsası «dəqiqlik vacib deyil» idi və bu, hələ də DOĞRUDUR. Lakin
buraxılan şey dəqiqlik deyilmiş: **BİTMƏYƏN donma tamamilə görünməzdir.**
`QTimer` əsas sapdadır, yəni əsas sap bir daha açılmasa taymer HEÇ VAXT işə
düşmür və jurnala BİR SƏTİR də düşmür.

Bu, ölçülən faktdır. 26.08.2026 sessiyası::

    22:06:36  MAIN_THREAD_STALL  1208 ms      ← son jurnal sətri
    22:06:36 → 22:07:53          TAM SÜKUT
    22:07:53  Windows: AppHangB1 "stopped interacting with Windows"

Yəni tətbiq 77 saniyə (istifadəçinin təsvirində «saatlarla») donmuş qaldı və
`app.log` bu barədə HEÇ NƏ bilmirdi — səbəbi araşdırmaq üçün heç bir sübut
qalmamışdı.

`MainThreadWatchdog` məhz bunu bağlayır: nəbzi ƏSAS SAP vurur (mövcud
`QTimer`-in özü), yoxlamanı isə AYRI daemon sap aparır. Hədd aşılanda
watchdog əsas sapın PYTHON YIĞININI (`sys._current_frames()`) jurnala yazır
— yəni növbəti donma «harada ilişdiyini» ÖZÜ deyir, biz təxmin etmirik.

NİYƏ `QThread` DEYİL, XAM `threading.Thread`: watchdog-un işi Qt-yə HEÇ
TOXUNMUR (yalnız oxuma + jurnal). `QThread` işlətsəydik, watchdog Qt-nin
hadisə infrastrukturundan ASILI olardı — halbuki onun bütün mənası məhz
həmin infrastruktur ilişəndə işləməkdir.

──────────────────────────────────────────────────────────────────────────────
NİYƏ İSTEHSALATDA DA AÇIQDIR, YALNIZ TESTDƏ YOX
──────────────────────────────────────────────────────────────────────────────
İki taymer siqnalı arasında `perf_counter()` oxumaq ölçüləbilən yük DEYİL
(500 ms-də bir çağırış). Buna qarşılıq götürdüyümüz şey böyükdür: mağazadakı
maşında baş verən donma bizə ÖZÜ xəbər verir — həmin PC-yə çıxış tələb
etmədən, istifadəçinin «bir az ağır idi» təsvirinə güvənmədən.

Hədd `KOMPASOS_STALL_WARN_MS` ilə dəyişilir. Bu, `system_limits` açarı DEYİL
(CLAUDE.md bölmə 5): dəyər bazadan oxunsaydı, monitor bazadan ƏVVƏL — məhz
açılış yolunda, ən çox donan yerdə — işə düşə bilməzdi. Dövri asılılıq
`HARDWARE_PROBE_TIMEOUT_SECONDS` ilə eynidir.
"""

from __future__ import annotations

import os
import sys
import threading
import traceback
from time import perf_counter
from typing import TYPE_CHECKING, Final

from PySide6.QtCore import QObject, QTimer, Signal

from src.shared.logger import LogChannel, get_logger

if TYPE_CHECKING:
    from collections.abc import Callable

_log = get_logger(__name__)
_error_log = get_logger(__name__, channel=LogChannel.ERROR)

#: Nəbz aralığı. 500 ms qəsdən seçilib: insan gözü ~100 ms-dən qısa
#: kilidlənməni onsuz da hiss etmir, daha tez-tez soruşmaq isə yalnız jurnalı
#: doldurardı.
HEARTBEAT_INTERVAL_MS: Final = 500

#: Bu qədər GECİKMƏ donma sayılır. 1000 ms — «kliklədim, cavab yoxdur»
#: hissinin başladığı hədd. Aşağı salsaq hər açılış animasiyası jurnala
#: düşərdi; qaldırsaq istifadəçinin şikayət etdiyi 1–3 saniyəlik kilidlənmələr
#: görünməz qalardı.
DEFAULT_STALL_THRESHOLD_MS: Final = 1000

#: Həddi dəyişən mühit açarı (`.env.example`-də sənədləşdirilib).
STALL_ENV_KEY: Final = "KOMPASOS_STALL_WARN_MS"

#: Nəbz bu qədər KÖHNƏLƏNDƏ donma «bitməyən» sayılır və watchdog yığını yazır.
#: 3000 ms seçilib, çünki Windows-un öz «Not Responding» qərarı 5 saniyədədir:
#: bizim sətir ondan ƏVVƏL düşməlidir ki, istifadəçi ağ pəncərəni görəndə
#: səbəb ARTIQ jurnalda olsun.
DEFAULT_HANG_THRESHOLD_MS: Final = 3000

#: Watchdog-un nəbzi yoxlama aralığı. Həddin üçdə birindən qısa olmalıdır,
#: əks halda 3 saniyəlik donma iki yoxlama arasına düşüb gec görünərdi.
WATCHDOG_POLL_MS: Final = 1000

#: Donma davam etdikcə TƏKRAR yığın yazmaq aralığı. Sətir hər saniyə
#: təkrarlansaydı, 10 dəqiqəlik donma 600 eyni yığınla jurnalı doldurardı və
#: sonrakı araşdırma faylı oxuya bilməzdi.
HANG_REPEAT_MS: Final = 30_000

#: Həddi dəyişən mühit açarı (`.env.example`-də sənədləşdirilib).
HANG_ENV_KEY: Final = "KOMPASOS_STALL_HANG_MS"


def stall_threshold_ms(environ: dict[str, str] | None = None) -> int:
    """Mühitdən oxunan hədd — səhv dəyər SÜKUTLA defolta qayıdır.

    Səhv yazılmış diaqnostika açarı tətbiqi işə salmamaq üçün SƏBƏB DEYİL:
    monitor köməkçi alətdir, onun ucbatından proqramın açılmaması ölçmək
    istədiyimiz problemdən betər olardı. Ona görə burada istisna atılmır,
    lakin dəyər jurnala düşür ki, «niyə hədd tətbiq olunmadı» sualı cavabsız
    qalmasın.
    """
    return _positive_ms(STALL_ENV_KEY, DEFAULT_STALL_THRESHOLD_MS, environ)


def hang_threshold_ms(environ: dict[str, str] | None = None) -> int:
    """Watchdog-un «bitməyən donma» həddi — `stall_threshold_ms` ilə eyni qayda.

    NİYƏ `system_limits` DEYİL (CLAUDE.md bölmə 5): watchdog açılış yolunda,
    bazadan ƏVVƏL qalxır — məhz ən çox donan yerdə. Dəyəri bazadan oxumaq
    dövri asılılıq yaradardı; bu, `KOMPASOS_STALL_WARN_MS` ilə eyni qərardır.
    """
    return _positive_ms(HANG_ENV_KEY, DEFAULT_HANG_THRESHOLD_MS, environ)


def _positive_ms(key: str, fallback: int, environ: dict[str, str] | None) -> int:
    """Mühit açarından müsbət tam ədəd; yararsız dəyər defolta qayıdır."""
    raw = (environ if environ is not None else os.environ).get(key, "").strip()
    if not raw:
        return fallback
    try:
        value = int(raw)
    except ValueError:
        _log.warning("STALL_THRESHOLD_INVALID", extra={"key": key, "value": raw})
        return fallback
    if value <= 0:
        _log.warning("STALL_THRESHOLD_INVALID", extra={"key": key, "value": raw})
        return fallback
    return value


class StallMonitor(QObject):
    """Əsas sapın kilidlənmələrini ölçür və jurnala yazır.

    Attributes:
        stalled: Donma aşkarlandıqda yayılır — arqument millisaniyədir.
            Testlər buna qoşulur; istehsalatda heç kim qoşulmur, çünki
            istifadəçiyə göstəriləcək bir şey yoxdur (donma ARTIQ bitib).
    """

    stalled = Signal(int)

    def __init__(
        self,
        *,
        threshold_ms: int | None = None,
        interval_ms: int = HEARTBEAT_INTERVAL_MS,
        parent: QObject | None = None,
        clock: Callable[[], float] = perf_counter,
        watchdog: MainThreadWatchdog | None = None,
    ) -> None:
        super().__init__(parent)
        #: Bitməyən donmanı görən kənar sap (bax modul başlığı, DEEP-3).
        #: `None` ötürülə bilər — testlərin böyük hissəsi yalnız gecikmə
        #: hesabını yoxlayır və orada əlavə sap yalnız qeyri-sabitlik gətirərdi.
        self._watchdog = watchdog
        self._threshold_ms = threshold_ms if threshold_ms is not None else stall_threshold_ms()
        self._interval_ms = interval_ms
        self._clock = clock
        self._last = clock()
        #: Ən uzun donma — sessiyanın sonunda bir rəqəmlə hesabat vermək üçün.
        self.worst_ms = 0
        #: Aşkarlanan donmaların sayı.
        self.count = 0
        self._timer = QTimer(self)
        self._timer.setInterval(interval_ms)
        self._timer.timeout.connect(self._tick)

    @property
    def threshold_ms(self) -> int:
        return self._threshold_ms

    def start(self) -> None:
        """Ölçməyə başlayır. Təkrar çağırış zərərsizdir."""
        self._last = self._clock()
        if self._watchdog is not None:
            self._watchdog.beat()
            self._watchdog.start()
        self._timer.start()

    def stop(self) -> None:
        self._timer.stop()
        if self._watchdog is not None:
            self._watchdog.stop()

    def _tick(self) -> None:
        """Taymer nə qədər GEC işə düşdü — fərq elə donmanın özüdür.

        NƏBZ BİRİNCİ VURULUR, hesabdan ƏVVƏL: bu çağırışın ÖZÜ «əsas sap
        hadisə dövrəsindədir» sübutudur və watchdog-un yanlış həyəcan
        verməməsi ondan asılıdır.
        """
        if self._watchdog is not None:
            self._watchdog.beat()
        now = self._clock()
        elapsed_ms = int((now - self._last) * 1000)
        self._last = now
        lag_ms = elapsed_ms - self._interval_ms
        if lag_ms < self._threshold_ms:
            return
        self.count += 1
        self.worst_ms = max(self.worst_ms, lag_ms)
        _log.warning(
            "MAIN_THREAD_STALL",
            extra={"stall_ms": lag_ms, "threshold_ms": self._threshold_ms},
        )
        self.stalled.emit(lag_ms)


class MainThreadWatchdog:
    """Əsas sapın nəbzini KƏNARDAN izləyən daemon sap (səbəb modul başlığında).

    `StallMonitor`-dan fərqi bir cümlədədir: `StallMonitor` donma BİTƏNDƏ onu
    ölçür, watchdog isə donma DAVAM EDƏRKƏN onu görür. İkisi bir-birini əvəz
    etmir — birincisi «nə qədər çəkdi», ikincisi «harada ilişdi» sualına
    cavab verir.

    `QObject` DEYİL: Qt-yə heç bir toxunuşu yoxdur, ona görə Qt ömür-idarəsinə
    də ehtiyacı yoxdur. Sap `daemon`-dur — proses bağlananda watchdog onu
    saxlaya bilməz.
    """

    def __init__(
        self,
        *,
        threshold_ms: int | None = None,
        poll_interval_ms: int = WATCHDOG_POLL_MS,
        repeat_ms: int = HANG_REPEAT_MS,
        clock: Callable[[], float] = perf_counter,
    ) -> None:
        # PARAMETR ADI `threshold_ms`-dir, `hang_threshold_ms` YOX: sonuncu
        # modul funksiyasının adıdır və parametr onu KÖLGƏLƏYƏRDİ — defolt
        # yolunda `None()` çağırışı alınardı. Ad `StallMonitor` ilə də eynidir.
        self._threshold_ms = threshold_ms if threshold_ms is not None else hang_threshold_ms()
        self._poll_seconds = max(0.05, poll_interval_ms / 1000)
        self._repeat_ms = repeat_ms
        self._clock = clock
        self._main_thread_id = threading.main_thread().ident
        #: Nəbz TƏK `float` yazısıdır — CPython-da atomik olduğu üçün ayrıca
        #: kilid lazım deyil. Kilid qoysaydıq, watchdog məhz donmuş əsas sapın
        #: tutduğu kilidi gözləyə bilərdi, yəni öz məqsədini pozardı.
        self._last_beat = clock()
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None
        #: Cari donma epizodu barədə ən son yazının anı (təkrar-yazı sayğacı).
        self._reported_at: float | None = None
        #: Aşkarlanan bitməyən donmaların sayı — testlər və yekun hesabat üçün.
        self.hang_count = 0

    # ------------------------------- nəbz ------------------------------------ #

    def beat(self) -> None:
        """ƏSAS SAP çağırır: «mən hələ hadisə dövrəsindəyəm»."""
        self._last_beat = self._clock()
        if self._reported_at is not None:
            # Donma BİTDİ — bunu jurnalda bağlamaq lazımdır, əks halda
            # araşdırma «tətbiq bir daha açılmadı?» sualına cavab tapmazdı.
            self._reported_at = None
            _error_log.warning(
                "MAIN_THREAD_RECOVERED",
                extra={"threshold_ms": self._threshold_ms},
            )

    # ------------------------------- ömür ------------------------------------ #

    def start(self) -> None:
        """İzləməyə başlayır. Təkrar çağırış zərərsizdir."""
        if self._thread is not None and self._thread.is_alive():
            return
        self._stop.clear()
        self._last_beat = self._clock()
        self._thread = threading.Thread(target=self._run, name="stall-watchdog", daemon=True)
        self._thread.start()

    def stop(self) -> None:
        """İzləməni dayandırır və sapın bitməsini gözləyir (qısa)."""
        self._stop.set()
        thread = self._thread
        self._thread = None
        if thread is not None and thread.is_alive():
            thread.join(timeout=self._poll_seconds * 3)

    # ------------------------------- daxili ---------------------------------- #

    def _run(self) -> None:
        while not self._stop.wait(self._poll_seconds):
            self._check()

    def _check(self) -> None:
        elapsed_ms = int((self._clock() - self._last_beat) * 1000)
        if elapsed_ms < self._threshold_ms:
            return
        now = self._clock()
        if self._reported_at is not None and (now - self._reported_at) * 1000 < self._repeat_ms:
            return
        if self._reported_at is None:
            self.hang_count += 1
        self._reported_at = now
        _error_log.error(
            "MAIN_THREAD_HANG",
            extra={
                "hang_ms": elapsed_ms,
                "threshold_ms": self._threshold_ms,
                "impact": "hadisə dövrəsi cavab vermir — düymələr ölüdür",
                "main_thread_stack": self.main_thread_stack(),
            },
        )

    def main_thread_stack(self) -> str:
        """Əsas sapın CARİ Python yığını — donmanın YERİNİ göstərən sübut.

        `sys._current_frames()` KƏNAR sapdan oxunur və bu, təhlükəsizdir:
        funksiya hər sapın cari kadrına ANLIQ baxış verir, heç nəyi
        dayandırmır və heç bir kilid tələb etmir. Məhz buna görə donmuş sapı
        oxuya bilən yeganə vasitədir.

        Yığın NATIVE çağırışı GÖSTƏRMİR (məs. `cv2.read()`-in içi) — lakin onu
        ÇAĞIRAN Python sətrini göstərir, yəni sual «hansı əməliyyat?»-dan
        «həmin əməliyyatın harası?»-na daralır.
        """
        frames = sys._current_frames()
        frame = frames.get(self._main_thread_id) if self._main_thread_id is not None else None
        if frame is None:  # pragma: no cover — əsas sap həmişə mövcuddur
            return "əsas sapın kadrı tapılmadı"
        return "".join(traceback.format_stack(frame))


__all__ = [
    "DEFAULT_HANG_THRESHOLD_MS",
    "DEFAULT_STALL_THRESHOLD_MS",
    "HANG_ENV_KEY",
    "HANG_REPEAT_MS",
    "HEARTBEAT_INTERVAL_MS",
    "STALL_ENV_KEY",
    "WATCHDOG_POLL_MS",
    "MainThreadWatchdog",
    "StallMonitor",
    "hang_threshold_ms",
    "stall_threshold_ms",
]
