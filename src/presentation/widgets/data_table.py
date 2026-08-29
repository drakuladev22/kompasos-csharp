"""Cədvəl komponenti — Faza 4.2.

Maketdə cədvəllər (tenant siyahısı, istifadəçilər, audit log, serverlər) EYNİ
quruluşdadır: monoaralıqlı böyük-hərfli sütun başlıqları cədvəlin ÜSTÜNDƏ,
kənarsız; sətirlər isə bir kartın içində, aralarında 1px ayırıcı ilə.

──────────────────────────────────────────────────────────────────────────────
NİYƏ `QTableWidget` DEYİL
──────────────────────────────────────────────────────────────────────────────
`QTableWidget` xanaya yalnız mətn və ya ikon qoymağa imkan verir. Maketdəki
sətirlərdə isə status nöqtəsi + mətn, nişan (chip), avatar + ad, düymə kimi
BİRLƏŞMİŞ xanalar var. `setCellWidget()` ilə bunu qurmaq mümkündür, lakin o
zaman cədvəlin öz seçim/sıralama məntiqi həmin widget-lərlə uyğunsuzlaşır
(klik xanaya yox, içindəki widget-ə düşür).

Ona görə cədvəl adi `QVBoxLayout` sətirlərindən qurulur: hər sətir bir
widget-dir, istənilən məzmunu qəbul edir və kliki bütöv olaraq tutur. Say
minlərlə deyil (21 filial, ~50 server, ~200 istifadəçi), yəni virtuallaşdırma
tələb olunmur.
"""

from __future__ import annotations

from contextlib import contextmanager
from typing import TYPE_CHECKING, Final

from PySide6.QtCore import QSize, Qt, Signal
from PySide6.QtGui import QFont
from PySide6.QtWidgets import (
    QHBoxLayout,
    QLabel,
    QSizePolicy,
    QVBoxLayout,
    QWidget,
)

from src.presentation.i18n.text import az_upper
from src.presentation.theme.manager import enable_styled_background
from src.presentation.widgets import metrics
from src.presentation.widgets.layout_utils import clear_layout
from src.presentation.widgets.primitives import (
    Card,
    Divider,
    is_activation_key,
    plain_label,
)
from src.presentation.widgets.safe_text import plain_tooltip

if TYPE_CHECKING:
    from collections.abc import Iterator

    from PySide6.QtGui import QKeyEvent, QMouseEvent, QResizeEvent

    from src.presentation.theme.manager import ThemeManager


class Column:
    """Sütun tərifi.

    Args:
        title: Başlıq mətni (böyük hərflərə çevrilir).
        width: Sabit en. `None` → qalan yeri tutur (yalnız BİR sütun belə
            ola bilər, əks halda enlər qeyri-müəyyən olur).
        mono: Xana dəyəri monoaralıqlı yazılsın. Maketdə versiya, ID, tarix,
            saat, məbləğ və ölçü sütunları belədir — sabit enli rəqəm sütunu
            şaquli düzür, ona görə iki sətri gözlə tutuşdurmaq mümkün olur.
            Dəyişkən enli şriftdə `1` ilə `8` fərqli en tutur və sütun
            "titrəyir". AD sütunları bu bayrağı ALMIR — ad rəqəm deyil.
    """

    __slots__ = ("mono", "title", "width")

    def __init__(self, title: str, width: int | None = None, *, mono: bool = False) -> None:
        self.title = title
        self.width = width
        self.mono = mono


#: Sütun nə qədər sıxıla bilər. Bundan aşağı düşsə xana «…»-dan ibarət olardı.
#: Ölçüldü: ən geniş cədvəl (`ExceptionsScreen`, 1084px) 1036px-lik sahəyə
#: sığmaq üçün cəmi **%8** sıxılmalıdır — yəni real ekranda bu döşəməyə heç
#: vaxt çatılmır, o, yalnız ekstremal dar pəncərənin qoruyucusudur.
_MIN_COLUMN_WIDTH: Final = 48


class ElidingLabel(QLabel):
    """Öz eninə sığmayan mətni «…» ilə kəsən etiket — TAM mətn tooltip-də.

    ──────────────────────────────────────────────────────────────────────────
    NİYƏ LAZIM OLDU (MONT-2)
    ──────────────────────────────────────────────────────────────────────────
    `Column.width` əvvəl `setFixedWidth()` ilə tətbiq olunurdu, yəni sütun HEÇ
    VAXT sıxıla bilmirdi. Nəticə ölçüldü::

        ExceptionsScreen     1132px minimum en
        DeviceAdminScreen    1064px
        SupportInboxScreen   1058px
        DashboardScreen      1057px

    1280px pəncərədə (spesifikasiyanın defolt ölçüsü) sidebar 244px alır və
    məzmuna **1036px** qalır — yəni dördü də sığmırdı.

    QÜSUR BİR EKRANDA QALMIRDI: ekranlar bir `QStackedWidget` paylaşır və yığın
    uşaqlarının ƏN GENİŞİNİ götürür (bu, `data_table.py`-ın öz footnote
    şərhində ARTIQ yazılmışdı). Yəni tək `ExceptionsScreen` BÜTÜN ekranlarda
    üfüqi sürüşdürmə zolağı yaradırdı.

    İndi sütun `maximumWidth` + nisbi dartılma alır: yer bol olanda görünüş
    ƏVVƏLKİ KİMİ qalır (widget öz maksimumundadır), yer çatmayanda isə
    sütunlar NİSBƏTİ SAXLAYARAQ sıxılır. Başlıq və xanalar EYNİ parametrləri
    aldığı üçün sütunlar düzülüşünü itirmir.

    MƏTN SÜKUTLA İTMİR: sıxılmış xana mətni «…» ilə kəsir və tam dəyəri
    tooltip-də saxlayır — `NavButton` ilə eyni qərar (`buttons.py`).
    """

    def __init__(self, text: str = "", parent: QWidget | None = None) -> None:
        super().__init__(text, parent)
        self.setTextFormat(Qt.TextFormat.PlainText)
        #: Tam mətn AYRICA saxlanılır: `text()` artıq kəsilmiş ola bilər və
        #: ondan yenidən elide etmək dəyəri həmişəlik itirərdi (`NavButton`
        #: sinif başlığındakı eyni tələ).
        self._full_text = text
        if text:
            self.setToolTip(plain_tooltip(text))

    def setText(self, text: str) -> None:  # noqa: N802 — Qt API
        self._full_text = text
        self.setToolTip(plain_tooltip(text) if text else "")
        super().setText(text)
        self._apply_elide()

    def full_text(self) -> str:
        """Kəsilməmiş dəyər — testlər və tooltip üçün."""
        return self._full_text

    def resizeEvent(self, event: QResizeEvent) -> None:  # noqa: N802 — Qt API
        super().resizeEvent(event)
        self._apply_elide()

    def _apply_elide(self) -> None:
        """Cari enə görə kəsir. En bilinmirsə TAM mətn qalır (keçici hal)."""
        width = self.width()
        if width <= 0 or not self._full_text:
            return
        elided = self.fontMetrics().elidedText(self._full_text, Qt.TextElideMode.ElideRight, width)
        if elided != super().text():
            super().setText(elided)

    def minimumSizeHint(self) -> QSize:  # noqa: N802 — Qt API
        """Minimum en mətndən ASILI DEYİL — səbəb sinif başlığındadır."""
        hint = super().minimumSizeHint()
        return QSize(0, hint.height())


class TableRow(QWidget):
    """Bir cədvəl sətri — klik edilə bilən, seçilə bilən.

    Signals:
        clicked: Sətrə klik (detal paneli açmaq üçün).
    """

    clicked = Signal()

    def __init__(
        self,
        columns: list[Column],
        cells: list[QWidget | str],
        theme: ThemeManager,
        *,
        highlighted: bool = False,
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        if len(cells) != len(columns):
            raise ValueError(f"Sətirdə {len(cells)} xana var, sütun sayı isə {len(columns)}")

        self._theme = theme
        self._highlighted = highlighted
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setSizePolicy(QSizePolicy.Policy.Expanding, QSizePolicy.Policy.Fixed)
        # Sətir klik edilə bilir, deməli klaviatura ilə də seçilə bilməlidir —
        # əks halda cədvəldəki detal panelini yalnız siçanla açmaq olardı.
        self.setProperty("variant", "table-row")
        self.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        # QSS-dən gələn (fokus) sərhədin FAKTİKİ çəkilməsi üçün lazımdır:
        # adi `QWidget` törəməsi üslub fonunu/sərhədini sükutla iqnor edir
        # (bax `theme/manager.enable_styled_background` izahı).
        enable_styled_background(self)

        layout = QHBoxLayout(self)
        # 18/14 əvəzinə 16/12 — fərq QSS-dəki 2px-lik ŞƏFFAF fokus sərhədidir.
        # Cəmi yenə 18/14-dür, yəni maketin sətir hündürlüyü dəyişmir və sətir
        # fokus alanda "sıçramır".
        layout.setContentsMargins(16, 12, 16, 12)
        layout.setSpacing(0)

        for column, cell in zip(columns, cells, strict=True):
            widget = self._to_widget(cell, mono=column.mono)
            _apply_column_width(layout, widget, column)

        self._apply_background()

    def _to_widget(self, cell: QWidget | str, *, mono: bool = False) -> QWidget:
        # Hazır widget OLDUĞU KİMİ qalır: onu göndərən çağırış nöqtəsi öz
        # rolunu (nişan, status nöqtəsi, düymə) artıq seçib — burada üstündən
        # yazmaq həmin qərarı sükutla ləğv edərdi.
        if isinstance(cell, QWidget):
            return cell
        # `plain_label` DEYİL, `ElidingLabel`: sıxılan sütunda adi etiket mətni
        # «…» olmadan SƏRT kəsir (Qt-nin sənədləşdirilmiş davranışı) və dəyər
        # sükutla itir. Mətn rejimi (`PlainText`) `ElidingLabel`-in özündə
        # qurulur, yəni `primitives.py`-dakı qayda pozulmur.
        label = ElidingLabel(cell)
        if mono:
            label.setProperty("variant", "mono")
        font = label.font()
        font.setPixelSize(13)
        label.setFont(font)
        return label

    def _apply_background(self) -> None:
        # Maketdə seçilmiş/ilk sətir bir ton fərqli fondadır (`#F7F9FC`).
        color = self._theme.color("--color-neutral-bg") if self._highlighted else "transparent"
        self.setStyleSheet(f"background-color: {color};")

    def set_highlighted(self, highlighted: bool) -> None:
        self._highlighted = highlighted
        self._apply_background()

    def _activate(self) -> None:
        # Siçan və klaviatura tək yoldan keçir — bax `primitives.FilterChip`.
        self.clicked.emit()

    def mousePressEvent(self, event: QMouseEvent) -> None:  # noqa: N802 - Qt adlandırması
        if event.button() is Qt.MouseButton.LeftButton:
            self._activate()
        super().mousePressEvent(event)

    def keyPressEvent(self, event: QKeyEvent) -> None:  # noqa: N802 - Qt adlandırması
        if is_activation_key(event):
            self._activate()
            event.accept()
            return
        super().keyPressEvent(event)


def _apply_column_width(layout: QHBoxLayout, widget: QWidget, column: Column) -> None:
    """Sütun enini HƏM başlığa, HƏM xanaya EYNİ qayda ilə tətbiq edir.

    İKİ ÇAĞIRIŞ YERİ ÜÇÜN BİR FUNKSİYA: başlıq (`DataTable._build_header`) və
    sətir (`TableRow.__init__`) eyni qaydanı işlətməlidir — ayrılsalar sütunlar
    bir-birindən sürüşər və cədvəl oxunmaz olardı. Əvvəl qayda iki yerdə
    TƏKRARLANIRDI; bu funksiya onu bir mənbəyə yığır.

    `setFixedWidth` ƏVƏZİNƏ `maximumWidth` + NİSBİ DARTILMA: səbəb və ölçülər
    `ElidingLabel` başlığındadır. Yer bol olanda nəticə eynidir (widget
    maksimumuna çatır), yer darda isə sütunlar nisbəti saxlayaraq sıxılır.
    """
    if column.width is None:
        layout.addWidget(widget, 1)
        return
    widget.setMinimumWidth(min(column.width, _MIN_COLUMN_WIDTH))
    widget.setMaximumWidth(column.width)
    # DARTILMA ƏMSALI = SÜTUNUN ÖZ ENİ: sıxılma nisbəti sütun enlərinin
    # nisbətini saxlayır, yəni dar sütun geniş sütundan daha çox itirmir.
    layout.addWidget(widget, column.width)


class DataTable(QWidget):
    """Başlıq sətri + kart içində sətirlər.

    Signals:
        row_selected: Sətir indeksi.
    """

    row_selected = Signal(int)

    def __init__(
        self,
        columns: list[Column],
        theme: ThemeManager,
        *,
        footnote: str = "",
        parent: QWidget | None = None,
    ) -> None:
        super().__init__(parent)
        self._columns = columns
        self._theme = theme
        self._rows: list[TableRow] = []
        self._selected: int | None = None

        layout = QVBoxLayout(self)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(metrics.SPACE_MS)

        layout.addWidget(self._build_header())

        # Sətirlər kartın İÇİNDƏ yaşayır — kartın `padding`-i sıfırdır, çünki
        # boşluq hər sətrin öz `contentsMargins`-indədir (ayırıcı xətt kartın
        # kənarına qədər uzanmalıdır).
        self._card = Card(padding=0, spacing=0)
        self._body = self._card.body()
        layout.addWidget(self._card)

        if footnote:
            from src.presentation.widgets.primitives import muted_label  # noqa: PLC0415

            note = muted_label(footnote)
            # SÖZƏ GÖRƏ SARILMA MƏCBURİDİR. Sarılmayan uzun qeyd sətri öz
            # eninə görə bütün cədvəli — deməli ekranı — genişləndirir.
            # Ekranlar bir `QStackedWidget`-i paylaşdığı üçün nəticə YALNIZ
            # o ekranda qalmır: yığın uşaqlarının ƏN GENİŞİNİ götürür və
            # üfüqi sürüşdürmə zolağı BÜTÜN ekranlarda peyda olur.
            note.setWordWrap(True)
            layout.addWidget(note)

        layout.addStretch(1)

    def _build_header(self) -> QWidget:
        """Monoaralıqlı, böyük hərfli, kənarsız başlıq sətri."""
        header = QWidget()
        layout = QHBoxLayout(header)
        layout.setContentsMargins(18, 0, 18, 0)
        layout.setSpacing(0)

        for column in self._columns:
            label = plain_label(az_upper(column.title))
            label.setProperty("variant", "mono-muted")
            font = label.font()
            font.setPixelSize(11)
            font.setWeight(QFont.Weight.DemiBold)
            font.setLetterSpacing(QFont.SpacingType.AbsoluteSpacing, 0.9)
            label.setFont(font)
            _apply_column_width(layout, label, column)

        return header

    # ------------------------------- sətirlər -------------------------------- #

    @contextmanager
    def bulk_update(self) -> Iterator[None]:
        """Çoxsətirli doldurma üçün örtük — cədvəl doldurulduğu MÜDDƏTDƏ gizlidir.

        ──────────────────────────────────────────────────────────────────────
        NİYƏ LAZIMDIR — ÖLÇÜLMÜŞ RƏQƏMLƏR (DEEP-4)
        ──────────────────────────────────────────────────────────────────────
        `add_row()` GÖRÜNƏN valideynə widget əlavə edir. Qt hər belə əlavədə
        həmin widget-i DƏRHAL «polish» edir (üslub həlli, şrift metrikaları,
        `ShowToParent` hadisəsi) — yəni qiymət sətir sayına görə xətti YOX,
        SÜRƏTLƏ artan olur. `QT_QPA_PLATFORM=offscreen`, bu maşında::

            sətir   görünən cədvəl   gizli doldurma   qazanc
              200        230 ms          ~120 ms
              500        952 ms           302 ms      68%
             1000       3205 ms           651 ms      80%

        500 sətir istehsalatdakı FAKTİKİ tavandır (`EMPLOYEE_ROW_LIMIT`,
        `FULL_HISTORY_LIMIT`), yəni 952 ms — ölçülən `MAIN_THREAD_STALL`
        sətirlərinin (1–4 s) birbaşa payıdır.

        NƏ İŞLƏMƏDİ, NİYƏ: `setUpdatesEnabled(False)` (yalnız BOYAMANI
        dayandırır) və `QLayout.setEnabled(False)` (yalnız avtomatik
        yerləşdirməni dayandırır) ölçüldü — hər ikisi **0%** verdi. Qiymət
        boyama və ya yerləşdirmə deyil, hər widget-in POLISH-idir; onu yalnız
        valideynin gizli olması təxirə salır.

        NİYƏ «PARÇALARLA GÖNDƏRMƏ» (batch size) SEÇİLMƏDİ: parçalama hər
        parça arasında hadisə dövrəsinə qayıdır, yəni ÜMUMİ vaxtı UZADIR və
        istifadəçi yarımçıq dolan siyahı görür. Burada isə iş 3 dəfə QISALIR
        və siyahı bir anda, tam halda görünür. Üstəlik parçalama yeni bir
        Root parametri gətirərdi — halbuki bu, siyasət deyil, Qt-nin
        davranışının nəticəsidir.

        GÖRÜNMƏ VƏZİYYƏTİ BƏRPA OLUNUR, MƏCBUR EDİLMİR: cədvəl onsuz da
        gizlidirsə (hələ göstərilməmiş ekran, `QStackedWidget`-in cari
        olmayan səhifəsi) örtük heç nəyi dəyişmir — əks halda gizli səhifə
        doldurulduqda GÖRÜNƏN olardı.
        """
        was_visible = self.isVisible()
        if was_visible:
            self.setVisible(False)
        try:
            yield
        finally:
            if was_visible:
                self.setVisible(True)

    def add_row(self, cells: list[QWidget | str], *, highlighted: bool = False) -> TableRow:
        """Sətir əlavə edir və onu qaytarır.

        ÇOX SƏTİR ƏLAVƏ EDİLİRSƏ `bulk_update()` ÖRTÜYÜ İŞLƏDİLMƏLİDİR —
        səbəb və rəqəmlər oradadır.
        """
        if self._rows:
            self._body.addWidget(Divider())

        row = TableRow(self._columns, cells, self._theme, highlighted=highlighted)
        index = len(self._rows)
        row.clicked.connect(lambda idx=index: self._on_row_clicked(idx))
        self._body.addWidget(row)
        self._rows.append(row)
        return row

    def clear(self) -> None:
        """Bütün sətirləri silir — süzgəc dəyişdikdə."""
        clear_layout(self._body)
        self._rows.clear()
        self._selected = None

    @property
    def row_count(self) -> int:
        return len(self._rows)

    def _on_row_clicked(self, index: int) -> None:
        self.select(index)
        self.row_selected.emit(index)

    def select(self, index: int) -> None:
        """Sətri seçilmiş kimi işarələyir."""
        for position, row in enumerate(self._rows):
            row.set_highlighted(position == index)
        self._selected = index

    @property
    def selected_index(self) -> int | None:
        return self._selected


__all__ = ["Column", "DataTable", "TableRow"]
