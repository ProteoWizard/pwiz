# Skyline terminology that is hard to translate

These are the Skyline terms that gave translators the most trouble, where a literal rendering of the English reads wrong to a scientist in that language, or where Skyline means something narrower than the English word. Read the **Skyline meaning** column before translating: it is the sense Skyline uses, and the reason a dictionary translation is often wrong.

- **ru, ja, zh-Hans** are the renderings Skyline ships with (`.ru.resx`, `.ja.resx`, `.zh-Hans.resx`) where the English UI label is exactly this term. Russian was checked against Russian proteomics theses and journal articles; its sources are in `pwiz_tools/Shared/Translation/glossary.ru.tsv`. Japanese and Chinese are as currently shipped, not re-researched; see "Shipped renderings to check" below.
- **fr, es, de** are recommendations for future translations, researched in French, Spanish and German scientific writing (doctoral theses, journal articles, vendor manuals and terminology databases). Skyline is not translated into these languages yet.
- **†** marks a recommendation with no direct source in that language: the term is formed from attested parts, and a native-speaking scientist should confirm it.
- `TrickyTerminology.tsv` beside this file has the same table with the confidence of each fr/es/de entry and its evidence: source, link and a quote showing the term in use.

| English | Skyline meaning | ru | ja | zh-Hans | fr | es | de |
|---|---|---|---|---|---|---|---|
| Target / Targets | Skyline's tree items (proteins, peptides, molecules, precursors, transitions) and the Targets pane; also 'target' vs 'decoy'. Not a drug target, not an aim. | целевые объекты | ターゲット | 目标 | cible / cibles | diana / dianas | Target (das), Pl. Targets; in Komposita Ziel- (Zielpeptid, Zielverbindung) |
| Decoy | Shuffled or reversed sequences used to estimate FDR; always contrasted with target. | ложный | デコイ | 诱饵 | leurre | señuelo | Decoy (das); Decoy-Peptid, Decoy-Datenbank |
| Prediction / predicted | Settings tab and predicted values (retention time, collision energy, ion mobility) computed by a model or regression. | предсказание | 予測 | 预测 | prédiction / prédit(e) | predicción / predicho | Vorhersage (die); vorhergesagt |
| Predicted retention time | Retention time from an iRT or other regression. | предсказанное время удерживания | 予測保持時間 | 预测保留时间 | temps de rétention prédit | tiempo de retención predicho | vorhergesagte Retentionszeit (die) |
| Blank (sample type) | A sample without analyte used to measure background; a sample-type value. | холостой | ブランク | 空白 | blanc | blanco | Nullprobe (die) |
| Double blank | A blank with neither analyte nor internal standard. | двойной холостой | ダブルブランク | 双空白 | double blanc † | doble blanco † | Leerprobe (die) (ohne Analyt und ohne IS) |
| Quality control (sample type) | A QC sample; a sample-type value, not the general activity. | контроль качества | qc | 质量控制 | contrôle qualité (QC) | control de calidad (QC) | QC-Probe (die) |
| Fold change | Ratio between two groups in group comparison, plotted as log2 fold change. | кратное изменение | 倍率変化 / 変化率 | 变化倍数 / 倍数变化 | fold change | fold change (veces de cambio) | Fold Change (der); log2-Fold-Change † |
| Missed cleavages | Enzyme cleavage sites a peptide contains but that were not cut. | макс. число пропущенных сайтов расщепления | 最大未切断数 | 最大的漏切酶解位点数 / 最大遗漏的酶解位点数 | clivages manqués | cortes omitidos † | überlesene Schnittstellen (die, Pl.); Max. überlesene Schnittstellen |
| False discovery rate (FDR) | Expected fraction of false identifications among accepted ones (statistics, not detection). | доля ложноположительных идентификаций (FDR) | - | - | taux de fausses découvertes (FDR) | tasa de falsos descubrimientos (FDR) | Falscherkennungsrate (die) (FDR) |
| q value | Minimum FDR at which an identification is accepted. | q-значение | q値 | q 值 | valeur q | valor q | q-Wert (der) |
| Search engine | Peptide-spectrum matching software (Mascot, MSFragger...), not a web search engine. | поисковая программа | 検索エンジン | 搜索引擎 | moteur de recherche | motor de búsqueda | Suchmaschine (die) |
| Score / cut-off score | Numeric score of a match or peak, and the threshold applied to it. | пороговое значение оценки | カットオフスコア | 截止得分 / 截止值 | score / score seuil | puntuación / puntuación de corte | Score (der); Score-Schwellenwert (der) / Cut-off-Score |
| Library dot product (dotp) | Similarity of measured fragment intensities to library spectrum (normalized dot product). | скалярное произведение с библиотекой | ライブラリ内積 | 库点积 | produit scalaire avec la bibliothèque (dotp) † | producto escalar con la biblioteca (dotp) † | Bibliotheks-Skalarprodukt (das) (dotp) |
| Isotope dot product (idotp) | Similarity of measured precursor isotope distribution to the expected one. | изотопное скалярное произведение | 同位体内積 | 同位素点积值 / 同位素点积 | produit scalaire isotopique (idotp) † | producto escalar isotópico (idotp) † | Isotopen-Skalarprodukt (das) (idotp) † |
| Protein group | Set of proteins indistinguishable by their identified peptides. | группа белков (held; alt. белковая группа) | - | - | groupe de protéines | grupo de proteínas | Proteingruppe (die) |
| Unique peptides / proteotypic | Peptides whose sequence occurs in only one protein (or gene) of the background proteome. | уникальные пептиды; протеотипические | ユニークペプチド | 序列特异的肽段 / 唯一肽段 | peptides uniques / protéotypiques | péptidos únicos / proteotípicos | eindeutige Peptide (die, Pl.); proteotypisch |
| Background proteome | The FASTA-derived set of all proteins used to check peptide uniqueness. | фоновый протеом | バックグラウンドプロテオーム | 背景蛋白质组 | protéome de fond † | proteoma de fondo † | Hintergrundproteom (das) † |
| Digestion | Enzymatic (proteolytic) digestion of proteins into peptides. | расщепление | 消化 | 酶解 | digestion | digestión | Verdau (der) |
| Precursor | The ion selected for fragmentation (precursor ion). | прекурсор | プリカーサー | 母离子 | précurseur (ion précurseur) | precursor | Vorläuferion (das); Vorläufer (der) |
| Product ion / fragment ion | Ion produced by fragmentation of a precursor. | ион-продукт | プロダクトイオン | 子离子 | ion produit / ion fragment | ion producto / ion fragmento | Fragmention (das); Produkt-Ion (das) |
| Transition | A precursor m/z to product m/z pair monitored in SRM/MRM (and the corresponding row in Skyline). | переход | トランジション | 离子对 | transition | transición | Übergang (der); MRM-/SRM-Übergang |
| Collision energy | Energy applied in CID/HCD fragmentation. | энергия соударений | 衝突エネルギー | 碰撞能量 | énergie de collision | energía de colisión | Kollisionsenergie (die) |
| Declustering potential | SCIEX source voltage that breaks up clusters. | потенциал декластеризации | デクラスタリングポテンシャル | 去簇电压 | potentiel de déclusterisation (DP) | potencial de desagrupamiento (DP) | Declustering Potential (das) (DP) |
| Compensation voltage | FAIMS voltage selecting ions by differential mobility. | компенсирующее напряжение | 補償電圧 | 补偿电压 | tension de compensation (CV) | voltaje de compensación (CoV/CV) | Kompensationsspannung (die) (CV) |
| Collision cross section (CCS) | Ion-mobility-derived size measure of an ion. | сечение столкновения | 衝突断面積 | 碰撞横截面 | section efficace de collision (CCS) | sección eficaz de colisión (CCS) | Stoßquerschnitt (der) (CCS) |
| Isolation window | m/z range selected by the quadrupole for fragmentation (DIA windows). | окно изоляции | 単離ウィンドウ | 分离窗口 | fenêtre d'isolement | ventana de aislamiento | Isolationsfenster (das) |
| Resolving power | Instrument's ability to separate close m/z values (m/delta m). | разрешающая способность | 分解能 | 分辨力 | pouvoir de résolution | poder de resolución | Auflösungsvermögen (das) |
| Mass accuracy | Agreement of measured with theoretical m/z, in ppm. | точность измерения массы | 質量精度 | 质量准确度 | exactitude de masse | exactitud de masa | Massengenauigkeit (die) |
| Dwell time | Time spent measuring one transition per cycle on a triple quadrupole. | время накопления сигнала | - | - | dwell time | tiempo de permanencia | Dwell Time (die); Verweilzeit (die) |
| Injection | Introduction of one sample into the LC-MS (one injection = one acquired file); not 'injection time' (ion accumulation). | ввод пробы | - | - | injection | inyección | Injektion (die) |
| Run (acquisition) | One LC-MS acquisition of one sample. | прогон (held for reviewers; literature: анализ) | 実行 | 运行 | analyse | análisis | Lauf (der); LC-MS-Lauf |
| Replicate | Skyline's unit of results: one acquired sample/file set, technical or biological. | повтор | 繰り返し測定 / 複製 | 重复测定 | réplicat | réplica | Replikat (das) |
| Scheduled (method / acquisition) | Retention-time-scheduled SRM/PRM: each target measured only in a window around its expected retention time. | с расписанием | スケジュール | 预定的 | programmé(e) | programado | zeitgesteuert (Adj.); scheduled † |
| Extracted ion chromatogram (XIC) | Chromatogram built by extracting an m/z range from full-scan spectra. | экстрагированная ионная хроматограмма (XIC) | - | - | chromatogramme d'ion extrait (XIC) | cromatograma de iones extraídos (XIC) | extrahiertes Ionenchromatogramm (das) (XIC) |
| MS1 filtering | Skyline's extraction of precursor chromatograms from MS1 full scans. | фильтрация ms1 | ms1フィルタ | ms1 筛选 | filtrage MS1 † | filtrado de MS1 † | MS1-Filterung (die) † |
| Centroided / profile | Spectrum peak representation: reduced to centroids vs raw profile. | центроидный / профильный | セントロイド化 | 棒状图形式 / centroided | centroïde / profil | centroide / perfil | centroidiert / Profil (Profilmodus, der) |
| Demultiplex (overlapping windows) | Separating multiplexed / overlapping DIA isolation windows into individual spectra. | демультиплексирование | - | - | démultiplexage / démultiplexer | desmultiplexar † | Demultiplexing (das); demultiplexen † |
| Neutral mass | Mass of the uncharged molecule. | нейтральная масса | ニュートラル質量 | 中性质量 | masse neutre | masa neutra | Neutralmasse (die) † |
| Adduct | Ion formed with H+, Na+, NH4+ etc. in small-molecule work. | аддукт | 付加物 | 加合物 | adduit | aducto | Addukt (das) |
| Heavy / light | Isotope label types: stable-isotope-labeled (heavy) vs natural (light). | тяжелый / легкий | heavy | 重标 | lourd / léger | pesado / ligero | schwer / leicht (Adj.) |
| Surrogate standard | A standard used to normalize another analyte that has no standard of its own. | суррогатный стандарт | サロゲート標準 | 替代标准 | étalon de substitution † | estándar sustituto † | Surrogatstandard (der) † |
| Calibration curve | Response vs concentration regression of standards. | калибровочная кривая | 校正曲線 | 校准曲线 | courbe d'étalonnage | curva de calibración | Kalibrierkurve (die) |
| Regression weighting | Weighting of points in calibration regression (1/x, 1/x^2). | весовой фактор регрессии | 回帰の重み | 回归权重 | pondération (de la régression) | ponderación de la regresión | Gewichtung (die) |
| Limit of detection / quantification | LOD and LOQ (LLOQ) of a calibrated assay. | предел обнаружения | 検出限界 | 检出极限 / 检测限 | limite de détection / limite de quantification | límite de detección / límite de cuantificación (LOD / LOQ) | Nachweisgrenze (die) / Bestimmungsgrenze (die) |
| Normalized area | Peak area after normalization (to standards, median, TIC). | нормализованная площадь | 正規化面積 | 校准后面积 | aire normalisée | área normalizada | normalisierte Fläche (die); normalisierte Peakfläche |
| Missing value / imputation | Values absent in some replicates, and filling them in. | импутация; пропущенное значение | 補完 | 划定 | valeur manquante / imputation | valor faltante / imputación † | fehlender Wert (der) / Imputation (die) |
| Volcano plot | Plot of -log10 p value vs log2 fold change. | график volcano plot | ボルケーノプロット | 火山图 | volcano plot | gráfico de volcán (volcano plot) | Volcano-Plot (der) † |
| Peak picking | Choosing the chromatographic peak boundaries for a precursor. | выбор пика | - | - | sélection des pics † | selección de picos † | Peakauswahl (die) † |
| Explicit (values) | Per-molecule values entered by the user that override the computed ones. | явное | 明示的 | 明示 | explicite (valeurs explicites) † | explícito † | explizit (Adj.) † |

## Patterns across languages

- **"Blank" is a trap in regulated bioanalysis.** German forensic and clinical guidelines (GTFCh) call matrix *without analyte and without internal standard* "Leerprobe" or "Blank", which is Skyline's **Double blank**; Skyline's **Blank** (internal standard, no analyte) is a "Nullprobe" (zero sample). Check this sense in every language before rendering Blank / Double blank literally.
- **FDR is often mistranslated as the false positive rate.** French theses use «taux de faux positifs» about as often as «taux de fausses découvertes», and Spanish theses often write «tasa de falsos positivos». The false positive rate is a different statistic; use the "false discoveries" form. Russian has the same problem: «доля ложноположительных идентификаций» is the established expansion, not «частота ложных обнаружений».
- **Statistics and data-analysis terms often stay English.** Fold change, volcano plot and dwell time are usually left in English in French, Spanish and German theses (French: 111 HAL theses write "volcano plot", 1 writes «graphique en volcan»). Decoy is "Decoy" in German (39 hits against 0 for "Köder"). Acronyms (SRM, MRM, PRM, DIA, DDA, FDR, XIC, CCS, m/z, ppm) are not translated in any language checked.
- **"Target" is not a drug target or an aim.** Russian «мишень» reads as a drug target; Skyline's targets are «целевые объекты». Spanish theses use «diana»; German keeps "Target" and uses "Ziel-" in compounds.
- **Search engine means peptide-search software** (Mascot, MSFragger), but every language uses the same word as for a web search engine, which is fine.
- **Physics terms are translated, and wrong anglicisms are common.** French «librairie» for library and «précision de masse» for mass accuracy are frequent but wrong (use bibliothèque, exactitude de masse); German "Produktion" means "production" (use Fragmention, or Produkt-Ion with the hyphen as SCIEX does).
- **Vendor names leak through.** SCIEX's French and German manuals keep "Declustering Potential (DP)" in English; translators may follow either the manual or the translated term.
- **"Run" varies by region** in Spanish (carrera in Spain, corrida in Latin America); «análisis» is neutral. In Russian, «прогон» is unattested in the literature but «анализ» clashes with data analysis in the UI.

## Shipped renderings to check

Found while building this table; for Japanese and Chinese reviewers to confirm.

- zh-Hans **Imputation** is 划定 ("delimit"); the usual term is 插补 or 填补.
- zh-Hans **protein group** in `pwiz_tools/Shared/Translation/glossary.tsv` is 蛋白质组, which means proteome; a Chinese reviewer should choose the term for a group of indistinguishable proteins.
- zh-Hans **Normalized area** is 校准后面积 ("calibrated area"), and one **Normalization method** label is 校准方法 while the others say 归一化方法.
- zh-Hans **Centroided / profile** are partly untranslated ("centroided", "profile") next to 棒状图形式 / 轮廓形式.
- ja **Missed cleavages** is ミス開裂 in one string and 未切断 in the "Max missed cleavages" label.
- ja **Replicate** is 繰り返し測定 almost everywhere and 複製 in one label.
- ja **Heavy modifications** is 重い修飾 (literally "weighty modifications"); "heavy" elsewhere stays "heavy".
- ja **Quality control** as a sample type is left as "qc".

## Sources

French: 21 French-language theses from HAL (Paris, Lyon, Grenoble EDyP, Strasbourg LSMBO and others, including SRM/PRM theses that use Skyline), usage counts over all HAL theses, a Québec CEAEQ method, the INRS MétroPol calibration sheet and two SCIEX French manuals. Termium Plus, the OQLF and FranceTerme could not be read.

Spanish: about 30 Spanish-language theses and documents, mostly Universidad Autónoma de Madrid / CNIC / CBM proteomics theses (several using Skyline), the IAEA Spanish manual and SCIEX Spanish notes. TDX, Dialnet and several university repositories blocked automated reading.

German: 13 German doctoral theses (TU Dortmund ISAS, LMU München, Hamburg, KIT, Duisburg-Essen and others), the GTFCh guideline for forensic-toxicology method validation and the SCIEX 6500/6500+ German manual. Mainz, Kiel and Frankfurt repositories blocked automated reading.

Russian: see `pwiz_tools/Shared/Translation/glossary.ru.tsv`, 228 terms with Russian theses (ИБМХ, МГУ, Сеченовский университет) and journal articles (ЖАХ, Цитология, Масс-спектрометрия) as evidence.
