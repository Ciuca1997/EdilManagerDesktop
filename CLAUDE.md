# EdilManager Desktop

Gestionale per l'edilizia (dipendenti, presenze, fatture, cantieri) come **singola app WPF** con aggiornamento automatico.
Nasce dalla conversione del vecchio progetto `EdilManagerAPI` (API ASP.NET + frontend Flutter), che resta intatto in
`Documenti\Projects\EdilManagerAPI` e non serve più.

Questo file riassume lo stato del progetto ed è letto in automatico da Claude Code a inizio sessione.

## Convenzioni

- Rispondere, scrivere i messaggi di commit e i testi dell'interfaccia in **italiano**.
- Non fare commit né push se non richiesto: l'utente di solito esegue il push da solo.
- Compilare con `dotnet build EdilManagerDesktop.sln`; deve restare a 0 errori e 0 avvisi.
- Per provare l'app senza toccare i dati veri, impostare `EDILMANAGER_DATA_DIR` su una cartella temporanea.
- Una nuova schermata richiede: ViewModel, View (UserControl), `DataTemplate` in `App.xaml` e voce di menu in `MainViewModel`.
- La logica sui dati va nei servizi di `EdilManager.Infrastructure`, non nei ViewModel.

## Stack

- .NET 8, WPF, pattern MVVM con CommunityToolkit.Mvvm (attributi `[ObservableProperty]` / `[RelayCommand]`)
- Interfaccia con MaterialDesignThemes 5.4.0
- EF Core 9 + SQLite, un `IDbContextFactory` (contesti di vita breve, uno per operazione)
- Aggiornamenti con Velopack 1.2.161 (il tool `vpk` nel workflow è fissato alla stessa versione)
- Nel progetto Infrastructure ci sono anche MailKit (import PEC e invio posta SMTP), QuestPDF (export presenze), PdfPig (lettura fatture PDF) e
  `System.Security.Cryptography.ProtectedData` (DPAPI, per la password della posta: le classi che la usano hanno `[SupportedOSPlatform("windows")]`)

## Struttura

| Cartella | Contenuto |
|---|---|
| `EdilManager.Core` | Entità e DTO (nessuna dipendenza) |
| `EdilManager.Infrastructure` | `ApplicationDbContext`, migrazioni, servizi (`DipendenteService`, `PresenzaService`, `CantiereService`, `FatturaService`, `DashboardService`), parser FatturaPA, import PEC, export presenze |
| `EdilManager.Desktop` | App WPF: `ViewModels/`, `Views/`, `Services/` (dialog, navigazione, aggiornamenti), `App.xaml(.cs)` con DI e temi |
| `.github/workflows/release.yml` | Pubblicazione automatica delle Release |

Come funziona l'interfaccia:
- Il menu a sinistra e la navigazione stanno in `MainViewModel` (`INavigationService`: `Push`/`Pop`).
- Si è provato un contenitore a schede (Fatture | Fornitori | Scarti) ma non piaceva: la barra in alto è stata tolta. Fornitori è una voce di menu;
  Scarti è una pagina aperta dal pulsante «Scarti (n)» nella schermata Fatture. Meglio non riproporre le schede.
- Ogni ViewModel è collegato alla sua View con un `DataTemplate` in `App.xaml`: aggiungendo una schermata va aggiunto anche lì.
- Le finestre di dialogo (form, conferme, messaggi) usano il `DialogHost` di MaterialDesign tramite `DialogService`.

## Funzioni presenti

- **Dipendenti:** elenco, nuovo, modifica, elimina; dettaglio con anagrafica e presenze mensili (aggiungi, modifica, elimina, totali ore)
  e pulsante «Esporta presenze» (foglio del dipendente su un intervallo di mesi, PDF o CSV).
- **Presenze** (voce di menu, `PresenzeViewModel`/`PresenzeView`): griglia mensile con tutti i dipendenti in forza (righe) e i giorni
  (colonne, generate nel code-behind perché cambiano col mese); totali Ord./Straord. fissi accanto al nome.
  Un **dipendente può avere più presenze nello stesso giorno, una per cantiere** (e al massimo una senza cantiere; max 24 ore al giorno;
  indice unico filtrato su dipendente+data+cantiere, la regola «una senza cantiere» è nel servizio perché in SQLite i NULL sono distinti).
  Si scrivono le ore nella cella e Invio (`PresenzaService.ImpostaOreGiornoAsync`): il selettore «Ore ordinarie/straordinarie» decide quale
  tipo si vede e si modifica, «Nuove ore su» sceglie il cantiere delle ore inserite in celle vuote. Clic destro sulle celle selezionate:
  assegna il cantiere (`ImpostaCantiereAsync`, solo giorni con una presenza), «Dettaglio giorno…» (`PresenzaGiornoViewModel`: una riga per
  cantiere, `SalvaGiornoAsync`), «Cancella ore» (anche tasto Canc). Una cella con più cantieri è gialla, mostra la somma e non si modifica
  al volo: si apre il dettaglio del giorno. Pulsante «Esporta»: foglio del mese in PDF/CSV, anche solo per un cantiere (`EsportaViewModel`,
  `PresenzaService.EsportaMeseAsync`/`EsportaDipendenteAsync`, `PresenzaExportService`); CSV con `;`, virgola decimale e BOM per Excel.
  **Data di assunzione:** `PresenzaService` rifiuta di *creare* presenze prima dell'assunzione (inserimento, spostamento di data, nuovo
  cantiere in un giorno, cella vuota); una presenza già esistente (dati vecchi) si può invece correggere nella stessa data o eliminare.
  `DipendenteService.UpdateAsync` rifiuta un'assunzione successiva a presenze già registrate. Una presenza deve avere almeno un'ora
  (per toglierla si elimina).
  Le interfacce non offrono ciò che non è valido: nel dettaglio del dipendente «mese precedente» si ferma al mese di assunzione,
  nella maschera il calendario parte dall'assunzione, l'elenco dei mesi dell'esportazione parte da lì, e nella griglia i giorni prima
  dell'assunzione sono grigio scuro e non modificabili (l'avviso di «Aggiungi» resta solo per un'assunzione futura).
  Il dettaglio cantiere mostra le ore per dipendente (manodopera) e le ore totali. Il campo `OreStatordinarie` dell'entità ha un refuso
  storico (`Statordinarie`); i tipi nuovi usano `OreStraordinarie`.
- **Fatture:** elenco; un unico pulsante «Importa fatture» per uno o più file `.xml` (FatturaPA) o `.pdf` con riepilogo;
  `FatturaService.ImportaAsync` sceglie il parser in base all'estensione; i file non validi vengono rifiutati.
  Nell'XML (`FatturaPaParser`) imponibile e imposta sono la **somma di tutti i blocchi `DatiRiepilogo`** (uno per aliquota IVA) e il totale è
  `ImportoTotaleDocumento` se il file lo dichiara (bollo e arrotondamenti compresi, come nel PDF), altrimenti imponibile + imposta. Le fatture XML già
  importate prima di questa correzione non cambiano (un reimport non aggiorna una fattura già presente).
  Lo sconto di riga si legge da `DettaglioLinee/ScontoMaggiorazione` (solo `Tipo` SC con `Percentuale`; più sconti si compongono; le maggiorazioni MG no).
  Il PDF (`FatturaPdfParser`, PdfPig + regole sul testo) ha due percorsi: il PDF di visualizzazione standard della fattura
  elettronica (blocchi «Cedente/prestatore» e «RIEPILOGHI IVA E TOTALI», provato su 3 PDF reali di PA) è letto con regole
  precise e dà anche anagrafica fornitore, tipo documento (TD01, TD24...) e modalità di pagamento; qualsiasi altro PDF passa
  da regole generiche, meno affidabili. Non legge le righe di dettaglio né le scansioni (niente OCR).
  Il percorso standard è stato tarato su 597 PDF reali di ~110 fornitori (tutti in formato standard): li legge tutti, 595 con
  imponibile + imposta = totale esatto (gli altri 2 differiscono per bollo e per un arrotondamento di 0,01).
  Il riepilogo IVA si ricostruisce cercando le righe `%IVA [spese accessorie] imponibile imposta` coerenti con il totale, perché
  l'impaginazione cambia molto (85 forme diverse): numeri spezzati dal PDF (`12.000,0` + `0`), righe esenti senza aliquota
  (`N1 25,01 0`, anche con imponibile negativo), colonna spese accessorie, intestazione TD su più righe, bollo `SI`, ritenuta dopo il totale.
  Il fornitore è il blocco «Cedente/prestatore»; il «Terzo Intermediario» (es. Passepartout, TeamSystem) è un altro soggetto e va ignorato.
  Le righe di dettaglio (`Righe`/`LeggiRighe` in `FatturaPdfParser`) si leggono dal testo e si tengono solo se la somma dei totali di riga
  non si scosta dall'imponibile di più di 1 € (`ScartoMassimoRighe`: alcuni fornitori hanno righe fuori di qualche decina di centesimi nel documento
  stesso). Sulle 631 fatture reali (`Downloads\Fornitori`) ne passano **621 su 621** (le altre 10 sono scartate per CUP), e le righe sono coerenti: su 4.558
  righe quantità × prezzo (con sconto) = totale in tutte, descrizione mai vuota. Il PDF stampa spesso il totale di una riga **prima della riga**: da solo
  su una riga, a fondo pagina, oppure in coda a una riga di testo (`INE104 (Codifica 44,26`), a volte con lo sconto davanti (`180897 (Cod. -10.00% 62,54`).
  Il parser lo tiene «in sospeso» e lo dà alla prima riga successiva che finisce con l'aliquota senza totale. Trappole già risolte: con due decimali
  un importo ha la precedenza su uno con 3-5 (`lt 0,750` è testo); l'aliquota di una riga senza totale deve essere vera (0, 4, 5, 10, 22 o N...: «3,00» è
  una quantità); i totali possono avere più di due decimali (`511,521`, `27,272728`) e si arrotondano a due; le righe `Tipo dato:` e `Rif. testo:` sono
  metadati, mai importi; la riga «Dati Cassa Previdenziale» non ha quantità e prezzo (sono imponibile e % del contributo). Per cambiare il parser delle
  righe: rifare girare tutta la cartella e confrontare il numero di righe file per file con la versione prima (nessun file deve perderle).
  Il CUP si accetta solo nel formato esatto (lettera, 2 cifre, lettera, 11 cifre).
  **Più CUP diversi = fattura scartata** (`Cup.Trova` in Core, usato da `FatturaPdfParser.TrovaCup` e `FatturaPaParser.CupUnico`; lancia
  `InvalidOperationException`, quindi compare tra gli scarti con il motivo). Il CUP può stare in più punti (righe, note, causale, `CodiceCUP` di
  ordini/contratti/convenzioni nell'XML, `AltriDatiGestionali`) e ripetuto è lo stesso CUP. Si cerca ogni codice nel formato giusto, con o senza
  l'etichetta «CUP»; può essere attaccato ad altro testo (`CUP:H93E...Tipo`, `CUP H43E..____`). **I codici dopo «CIG» non sono CUP** (anche se nel formato
  di un CUP) e si ignorano. Sui 631 PDF reali: 2 con più CUP (Demetra, Edilizia Vecchi).
  **CUP scritto male = fattura scartata ma importabile** (`Cup.TrovaNonValidi`, `CupNonValidoException`): un codice dopo l'etichetta «CUP» che comincia con
  una lettera, ha almeno 8 caratteri e una cifra ma non il formato giusto (14 o 16 caratteri, una lettera al posto di una cifra). Finisce negli Scarti
  con il pulsante «Importa comunque» (`FatturaService.ImportaScartoAsync`): la fattura entra **senza cantiere** (si assegna poi da Fatture) e la scelta si
  ricorda per contenuto (`scarti\info\accettati.txt`, `ScartiService.AccettaCupNonValido`), così rilanciando «Importa cartella» non torna negli scarti. Un
  numero di sole cifre dopo «CUP» (`CUP: 00413395`) non è un refuso. Più CUP diversi invece non si può forzare. Sui 631 PDF reali: 8 con CUP scritto male.
  Il CUP scritto male si controlla **dopo** che la fattura si è letta bene (in `FatturaPdfParser.Parse`): un contratto o un preventivo con un «CUP» sbagliato si scarta
  per ciò che è (non è una fattura), senza «Importa comunque». «Importa comunque» legge in modalità non rigorosa (il file era già passato). Nell'XML un `CodiceCUP` che
  non sembra un CUP (`N/A`, `ND`, `-`, solo cifre: `Cup.SembraScrittoMale`) è un segnaposto e si ignora. Le scelte «Importa comunque» si dimenticano con
  «Svuota» negli Scarti e con il reset dei dati (non con il ripristino di un backup).
  Se P.IVA, numero, data o totale non si trovano il file è rifiutato. Per i PDF l'anagrafica di un fornitore già presente non viene sovrascritta.
  Attenzione: la P.IVA dell'azienda stessa compare come cessionario in ogni fattura, per questo nel percorso standard si legge solo il blocco del cedente.
- **Azienda** (`Azienda` nel database, una sola riga; `AziendaService`, `AziendaFormViewModel`): ragione sociale (obbligatoria), P.IVA con controllo
  della cifra di controllo (`DatiFiscali` in Core, usata anche dal parser PDF), codice fiscale, indirizzo, CAP, comune, provincia, telefono, email.
  Al primo avvio dopo l'aggiornamento (nessun dato) il modulo si propone da solo; «Più tardi» imposta `Impostazioni.AziendaSaltata` e non lo si
  riconsidera più, ma resta il blocco «Azienda» in cima alle Impostazioni. Il nome sostituisce il titolo nell'intestazione blu della barra
  laterale (con la P.IVA sotto; finché mancano i dati resta «EdilManager»), compare nel titolo della finestra e nell'intestazione dei PDF
  delle presenze. È nel database (non in `settings.json`) perché è un dato di lavoro e viaggia con i backup.
- **Impostazioni** (voce in fondo alla barra laterale, `ImpostazioniViewModel`; i valori stanno in `settings.json` nella cartella dati,
  gestito da `ImpostazioniService`: per aggiungere un'opzione basta una proprietà in `Impostazioni`).
  Il file non si perde per sbaglio: se è bloccato all'avvio (antivirus, sincronizzazione) la lettura si riprova e, finché resta bloccato, le modifiche non lo
  toccano (errore chiaro, e si rilegge a ogni accesso); se il contenuto non è un JSON valido se ne conserva una copia `settings.json.bad-<data>` prima di
  ripartire dai valori predefiniti. Contiene anche la password della posta (cifrata), quindi perderlo costa.
  Per ora c'è l'**archivio fatture** (`ArchivioFatture`): se attivo, ogni file importato (XML o PDF, anche se la fattura è già presente
  ma il file manca) viene copiato in `<destinazione>\fornitori\<fornitore>\` e, se la fattura ha un cantiere, anche in
  `<destinazione>\cantieri\<cantiere>\`. Il file si chiama `<data> <fornitore> - <numero>.<ext>` (nome dipendente solo dalla fattura:
  un reimport non crea doppioni e non sovrascrive mai; due fatture diverse che danno lo stesso nome, es. numeri `12/A` e `12-A`, prendono il
  suffisso ` (2)`, ` (3)`, e un file identico già presente si salta). I nomi di fornitore/cantiere sono quelli del database. Rinominare un cantiere
  rinomina anche la sua cartella (`CantiereService.RenameAsync` restituisce un avviso se non ci riesce). Una copia fallita non invalida
  l'import (avviso nel riepilogo e nel log); un file già dentro la cartella archivio non viene ricopiato. Nomi ripuliti per Windows
  (caratteri vietati, punto finale, nomi riservati, max 80 caratteri). Le cartelle dei fornitori non si rinominano se la denominazione
  cambia con un XML successivo. XML e PDF della stessa fattura finiscono entrambi nell'archivio (nomi diversi per estensione).
  Una fattura **già presente** il cui file è già in archivio non se ne vede aggiungere un altro con il suffisso (2), anche se i byte differiscono (un PDF riscaricato
  ha metadati diversi: succede con 78 coppie `_01` delle fatture reali): il suffisso resta solo per due fatture *nuove* con lo stesso nome (`12/A` e `12-A`).
- **Importa cartella** (pulsante nella schermata Fatture, `FatturaService.ImportaCartellaAsync`): cerca `.xml` e `.pdf` in una cartella
  e in tutte le sottocartelle, importa quelli validi e scarta gli altri con il motivo (riepilogo finale con conteggi e i primi problemi).
  Si importa con **un clic dalla cartella predefinita** (`Impostazioni.CartellaImportazione`): la prima volta, o se la cartella non esiste
  più (in quel caso lo dice), la si sceglie al momento e viene ricordata. Il pulsante con la cartella aperta accanto importa da
  un'altra cartella solo per quella volta. In Impostazioni si cambia o si toglie, e compare un avviso se coincide con (o contiene) la
  cartella dell'archivio fatture. Analogamente `Impostazioni.CartellaEsportazione` è la cartella in cui si apre il salvataggio dei fogli presenze
  (il nome del file si conferma sempre, per non sovrascrivere per sbaglio; senza impostazione Windows riapre l'ultima cartella usata).
  Gli XML sono elaborati prima dei PDF, così se esistono entrambi per la stessa fattura vince l'XML (più completo) e il PDF risulta duplicato.
  I PDF non nel formato standard sono accettati solo in modalità rigorosa (`FatturaPdfParser.Parse(..., rigoroso: true)`):
  imponibile, imposta e totale devono essere tutti trovati e coerenti, per non importare contratti o preventivi come fatture.
  Non legge `.xml.p7m` (fatture firmate) né scansioni. Provato su una cartella mista (XML non valido, PDF corrotto/vuoto, contratto,
  preventivo) e sulle 597 fatture reali (7 secondi).
  Sia «Importa cartella» sia «Importa fatture» passano da `EseguiImportAsync` (`FattureViewModel`): un dialogo di avanzamento
  (`ImportProgressViewModel`) blocca l'app e ha il pulsante «Annulla». L'annullamento si controlla tra un file e l'altro
  (ogni file è importato per intero o per niente) e il servizio restituisce il risultato parziale (`Annullata = true`), che
  viene mostrato nel riepilogo. Il dialogo si chiude solo dopo `Shown` (la View è caricata), altrimenti `DialogHost.Close` fallisce.
  Provato pilotando l'app vera con UI Automation (script usa e getta): avanzamento, annulla, riepilogo parziale.
- **Esporta fatture** (pulsante «Esporta» nella schermata Fatture, `EsportaFattureViewModel`, `EsportaFattureService`): copia in una cartella i file
  originali (XML/PDF) delle fatture con la **data della fattura** nell'anno scelto o in un periodo dal–al. Crea nella cartella scelta una sottocartella
  «Fatture 2026» (o «Fatture 2026-06-01 - 2026-07-31»), divisa a scelta: nessuna divisione, per cantiere, per fornitore, oppure cantiere e dentro fornitore
  (le fatture senza cantiere vanno in «Senza cantiere»). **I file vengono presi dall'archivio fatture** (`fornitori\<fornitore>\<nome file>`): il database non
  conserva gli originali, quindi le fatture importate con l'archivio spento compaiono solo nel riepilogo. Facoltativo il «Riepilogo fatture.csv»
  (`;`, virgola decimale, BOM; note di credito in negativo; colonna «File esportato» sì/no). Non sovrascrive mai: file identico = già a posto,
  file diverso con lo stesso nome = suffisso ` (2)`. Senza archivio impostato si può esportare solo il riepilogo. Cartella di apertura della scelta:
  `Impostazioni.CartellaEsportazione`.
- **Scarti** (pagina con «indietro» aperta dal pulsante «Scarti (n)» nella riga del filtro della schermata Fatture, arancione se ce ne sono; il numero
  si aggiorna a ogni `ReloadAsync` di `FattureViewModel`, quindi dopo un'importazione e al ritorno dalla pagina; `ScartiViewModel`/`ScartiView`, `ScartiService`): ogni file che l'importazione rifiuta (`Scartata`: non è una fattura,
  più CUP, importi incoerenti...) o non riesce a leggere (`Errore`, motivo con prefisso «Errore durante la lettura») viene **copiato** (gli originali non si toccano
  mai) in `<cartella dati>\scarti\` (fissa, `AppPaths.ScartiDirectory`; non cambia con l'archivio fatture e il reset dei dati non la tocca). Per ogni file c'è
  `scarti\info\<nome file>.json` con motivo, data, tipo (scarto/errore) e percorso di origine. Il file si riconosce dal **contenuto (SHA-256)**: scartarlo di
  nuovo aggiorna motivo e data senza doppioni; due file diversi con lo stesso nome prendono il suffisso ` (2)`. Un file già dentro la cartella scarti non viene
  ricopiato. Se un file scartato viene poi importato (o è già presente), esce da solo dall'elenco (`RimuoviSeImportato`: serve dopo un miglioramento del
  parser). La registrazione parte da `FatturaService.ImportaElencoAsync` e non fa mai fallire l'import: se la copia non riesce c'è un avviso nel riepilogo
  (`AvvisiScarti`) e in `error.log`. La pagina mostra file, motivo (a capo), data, dimensione, con ricerca; per riga: Apri (anche doppio clic), Mostra nella cartella,
  Elimina (conferma; cancella solo la copia); in alto «Svuota» e «Apri cartella». File cancellati a mano dalla cartella spariscono dall'elenco.
  Per i file scartati solo per un CUP scritto male compare anche «Importa comunque» (icona arancione, `Scarto.Importabile`): vedi «CUP scritto male» sopra.
  Il riepilogo dell'importazione rimanda a questa pagina. Provato sul percorso vero dell'import (cartella mista in database temporaneo) e pilotando l'app con UI Automation.
- **Fatture emesse** (pagina «Emesse», pulsante «Emesse (n)» nella riga del filtro di Fatture, che compare solo se ce ne sono; `EmesseViewModel`/`EmesseView`, sola visualizzazione):
  una fattura è **emessa** dall'azienda se la P.IVA del cedente è quella dei dati azienda (`Fattura.Emessa`, `Fattura.Cliente`; migrazione `FattureEmesse`; confronto sulle sole
  cifre, `PecImportService.PartiteIvaUguali`; senza P.IVA azienda compilata non si riconosce nulla e tutto resta come prima). Il **cliente** è il «Cessionario/committente» del
  documento (PDF e XML), salvato solo per le emesse. Sono ricavi, non costi, quindi **restano fuori da** elenco fatture (ricevute), Dashboard, fornitori (l'azienda non compare tra
  i fornitori), totali e conteggi dei cantieri, esportazione fatture. Hanno comunque il cantiere del loro CUP (sono ricavi di quel cantiere, utile per confronti futuri) ma non
  stanno nella sua cartella in archivio: l'archivio le mette in `emesse\<cliente>\<data> <cliente> - <numero>` (`ArchivioFatture.CartellaEmesse`, `TrovaFile(..., emessa)`).
  Il dettaglio mostra «CLIENTE» al posto del fornitore, senza stato di pagamento né «Assegna cantiere». Il riepilogo dell'importazione dice quante emesse ci sono.
  **Riclassificazione** (`FatturaService.RiclassificaEmesseAsync`, da `MainViewModel` all'avvio e quando i dati azienda cambiano): allinea le fatture già nel database alla P.IVA
  dell'azienda (anche all'indietro se la P.IVA cambia). Il cliente delle emesse già importate si completa **reimportando** il file (una fattura già presente non cambia, tranne questo).
- **Cantieri:** elenco con CUP e numero di fatture, ricerca per CUP o nome, rinomina (matita). Si creano da soli importando fatture con un CUP.
  **Nome dei nuovi cantieri:** un CUP mai visto crea un cantiere che si chiama come il CUP; a fine importazione (`FattureViewModel.NominaNuoviCantieriAsync`)
  compare un dialogo per ognuno (`NuovoCantiereViewModel`) con la fattura in cui è stato trovato (fornitore, numero, data, totale, prima riga) e il campo
  del nome. Salvare usa `CantiereService.RenameAsync`, quindi anche la cartella dell'archivio prende il nome scelto. «Più tardi» lo lascia così
  (nell'elenco ha l'etichetta «da nominare»: nome uguale al CUP), «Salta tutti» smette di chiedere. Il rilevamento viene da
  `EsitoSalvataggio.CantiereCreato` → `ImportCartellaResult.NuoviCantieri`.
  Una fattura **già presente** (reimport) non cambia mai e non crea cantieri: per l'archivio vale il cantiere salvato (`PecImportService.SalvaFatturaAsync`),
  così un reimport non rimette in cartelle sbagliate le fatture assegnate a mano. Provato su 597 PDF reali: 588 fatture distinte (9 file sono doppioni), reimport tutto duplicato.
  **Cantieri senza CUP** (pulsante «Nuovo cantiere»; `Cantiere.Interno`, `CantiereService.CreaInternoAsync`): hanno un codice interno `INT-0001`, `INT-0002`...
  nel campo CUP (mantiene l'indice unico e non può coincidere con un CUP vero), ma l'interfaccia scrive «senza CUP» (`CantiereListDto.CupTesto`/`Etichetta`).
  Le fatture si assegnano a mano: clic destro nell'elenco fatture (anche più righe) o pulsante nel dettaglio (`CantiereFatture`, `FatturaService.ImpostaCantiereAsync`);
  con l'archivio attivo i file già archiviati sotto il fornitore vengono copiati anche nella cartella del cantiere, che nasce così alla prima fattura
  (niente cartella alla creazione; i file nelle cartelle di altri cantieri non si cancellano). Quando arriva il CUP vero, «Imposta CUP» nel dettaglio
  lo sostituisce al codice interno (`ImpostaCupAsync`, formato controllato da `Cup` in Core): le fatture restano collegate perché puntano all'id. Se quel CUP
  appartiene già a un altro cantiere si rifiuta, senza unire i due cantieri.
  Non si può dare a un cantiere un nome già usato da un altro (o che per Windows darebbe la stessa cartella dell'archivio).
  Doppio clic sulla riga apre il **dettaglio** (`CantiereDetailViewModel`, `CantiereService.GetByIdAsync`): CUP, totale fatturato,
  riepilogo per fornitore, elenco fatture e pulsante «Rinomina».
- **Fornitori** (voce di menu tra Fatture e Cantieri): elenco con nome, P.IVA e numero di fatture, ricerca per nome o P.IVA.
  Doppio clic apre il **dettaglio** (`FornitoreDetailViewModel`, `FornitoreService`): anagrafica, totale e fatture.
  Dei fornitori si modificano solo **email e telefono** (pulsante «Modifica email e telefono», `FornitoreService.AggiornaContattiAsync`);
  il resto viene dalle fatture. Ciò che si scrive a mano resta (`Fornitore.ContattoModificato`): l'importazione non lo sovrascrive,
  nemmeno se lo si svuota. Se non è stato toccato a mano, un XML aggiorna email e telefono (se il file li ha, mai con valori vuoti)
  e un PDF li completa solo se mancavano (`PecImportService.Scegli`). Il telefono si legge dal cedente di XML (`Contatti/Telefono`) e PDF.
- **Contatti** (voce di menu dopo Cantieri, `ContattiViewModel`/`ContattiView`, `ContattoService`): rubrica con i **contatti inseriti a mano**
  (`Contatto`: nome, ruolo, email, telefono, note; es. il commercialista) e i **fornitori** (quelli con fatture ricevute, con email e telefono
  letti dalle fatture) nello stesso elenco, con filtro «Tutti / Miei contatti / Fornitori» e ricerca. Doppio clic: un contatto si modifica,
  un fornitore apre il dettaglio; la matita di un fornitore modifica solo email e telefono (`RecapitiFornitoreViewModel`). I fornitori non si
  eliminano da qui. Email controllata da `Contatti.EmailValida` (Core): una sola, con dominio e punto, senza spazi.
  **Invio mail dall'app** (concordato in tre passi; il gestore è **Libero**, webmail: quindi **SMTP diretto con MailKit**, non bozza `.eml` né `mailto:`
  che non allega). **Fatti tutti e tre i passi (rubrica, posta, invio delle presenze); l'invio di una mail con allegato dall'account Libero vero è stato provato dall'utente (3 dicembre 2026) e funziona.**
  - *Passo 2, scheda «Posta elettronica» in Impostazioni* (`PostaImpostazioniViewModel`, `PostaService`, `PostaImpostazioni`): indirizzo mittente, nome
    mostrato, password, e in un riquadro richiudibile server, porta, sicurezza (SSL/TLS 465 o STARTTLS 587) e utente; i valori iniziali sono quelli di
    Libero (`smtp.libero.it:465`, confermati dall'invio vero). Stanno in `settings.json` (`Impostazioni.Posta`); la **password è cifrata con DPAPI**
    (`ProtezioneSegreti`, utente di Windows corrente, mai in chiaro nel file né rimostrata nell'interfaccia) e se il file arriva da un altro PC/utente si
    chiede di reinserirla. «Salva», «Invia mail di prova» (spedisce al mittente stesso con i dati del modulo, anche non salvati) e «Rimuovi». Gli errori di
    rete e del server tornano come `InvalidOperationException` con messaggi leggibili (password rifiutata → «password per app» se c'è l'autenticazione a
    due fattori, certificato, porta, destinatario rifiutato...). `PostaService.InviaAsync(MessaggioPosta)` è l'API per il resto dell'app (destinatari, oggetto,
    testo, allegati come byte); il costruttore con `Func<SmtpClient>` serve solo alle prove (server finto con certificato autofirmato).
    **Provato con Libero vero** dall'utente (SSL/TLS, porta 465, mail con allegato inviata e arrivata). **Mai provato con STARTTLS** (porta 587). Nelle prove
    automatiche si usa un server SMTP finto in TLS (messaggio, allegato byte per byte, login giusto/sbagliato, destinatario rifiutato, server spento,
    certificato non fidato, connessione che cade dopo i dati).
  - *Passo 3, invio delle presenze:* pulsante «Invia» nella schermata Presenze (accanto a «Esporta», `PresenzeViewModel.InviaAsync`): se la posta non è
    configurata lo dice (rimanda a Impostazioni), altrimenti genera **un solo PDF** del mese con tutti i dipendenti (`PresenzaService.EsportaMeseAsync`, tutti i
    cantieri) e apre il **dialogo di invio** (`InviaMailViewModel`/`InviaMailView`, riutilizzabile): mittente, destinatario, oggetto e testo già scritti (con il nome
    dell'azienda) ma modificabili, allegato con «Apri» per controllarlo prima (copia temporanea ripulita alla chiusura), «Invia» / «Annulla» (durante l'invio
    diventa «Interrompi»). I destinatari sono i contatti **con un'email valida** (prima quelli manuali, poi i fornitori: `ContattoService.GetDestinatariAsync`).
    **Ultimo destinatario per funzione:** ogni funzione ha un codice (`FunzioniPosta`, es. `PresenzeMensili`) e la tabella `UltimiDestinatari` (database, non
    `settings.json`: viaggia con i backup) ricorda a chi si è spedito per ultimo; la prima volta si sceglie (nessuna preselezione), poi viene riproposto e, se lo si
    cambia, dalla volta dopo vale il nuovo. Si ricorda solo a invio riuscito; se il contatto è eliminato o perde l'email il suggerimento sparisce da solo.
    Per una nuova funzione basta un nuovo codice in `FunzioniPosta` e una chiamata a `InviaMailViewModel.CreaAsync`. La PEC per ora non interessa. Altri usi
    possibili: esportazione fatture al commercialista, «Scrivi al fornitore» dal dettaglio fattura.
    Provato con il server SMTP finto: PDF allegato identico, destinatario ricordato e cambiato, invio fallito che lascia il dialogo aperto senza ricordare nulla,
    nessun contatto con email; nell'app vera: pulsante nelle Presenze, dialogo (prima volta e destinatario ricordato) e avviso di posta non configurata.
- **Navigazione tra dettagli:** `DetailOpener` (servizio) apre fattura, fornitore o cantiere da qualsiasi schermata con «indietro».
  Nel dettaglio fattura fornitore e cantiere sono collegamenti; nelle liste dei dettagli il doppio clic apre la fattura.
  I totali di cantieri e fornitori sottraggono le note di credito (TD04, TD08: `Documenti.ConSegno`), che nelle liste si
  mostrano in negativo; nel database gli importi restano positivi come nel file originale.
- **Dashboard:** contatori e ore del mese.
- **Aggiornamenti:** controllo all'avvio, pulsante "Controlla aggiornamenti" in basso a sinistra.

  Dall'elenco (doppio clic sulla riga o freccia a destra) si apre il **dettaglio fattura** (`FatturaDetailViewModel`/`FatturaDetailView`,
  dati da `FatturaService.GetByIdAsync`): fornitore, documento, pagamento, righe e totali. I codici SDI (TDxx, MPxx) sono tradotti in testo.
  Le fatture importate da PDF hanno le righe solo se il parser le ha lette con la somma coerente; altrimenti la schermata lo dice.
- **Stato di pagamento delle fatture** (`Fattura.Stato` + `DataPagamento`, `Pagamenti` in Core, `FatturaService.ImpostaStatoAsync`, `StatoFatture` nel Desktop):
  nel database si salvano solo *Da pagare*, *Pagata* (con la data) e *In contestazione*; **«Scaduta» non è salvata ma calcolata**
  (da pagare con la scadenza passata), così non resta mai indietro. Se il documento non ha la scadenza (spesso nei PDF) si usa data fattura +
  `Impostazioni.GiorniScadenzaPredefiniti` (30; con 0 non scade mai), mostrata tra parentesi o come «(presunta)». Le note di credito non hanno stato.
  Le fatture già presenti all'aggiornamento sono «Da pagare» (migrazione `StatoPagamentoFatture`). Elenco fatture: filtro per stato,
  colonna Stato, selezione multipla e clic destro per cambiare stato a più fatture (per «Pagata» chiede la data, `PagamentoFormViewModel`);
  stessa colonna nei dettagli di cantiere e fornitore; nel dettaglio fattura i pulsanti di cambio stato; in dashboard le card «Da pagare» e «Scadute»
  (le contestate non contano); in Impostazioni il campo dei giorni.

Esiste nel codice ma **non ha ancora una schermata**: import da PEC (`PecImportService`).

## Dati e database

- Database, impostazioni e log: `%LocalAppData%\EdilManagerData` (`edilmanager.db`, `settings.json`, `backups\`, `logs\trace.log`, `logs\error.log`).
  `AppLog.Trace` scrive la cronologia (avvio, import file per file con esito e motivo); `AppLog.Error` scrive il dettaglio
  dell'eccezione in `error.log` e una riga di sintesi anche in `trace.log`. Oltre 5 MB il file diventa `.old`.
  Sono volutamente **fuori** da `%LocalAppData%\EdilManager`, la cartella di Velopack che viene sostituita a ogni aggiornamento.
- La variabile d'ambiente `EDILMANAGER_DATA_DIR` cambia la cartella dati (utile per prove senza toccare i dati veri).
- Le migrazioni si applicano all'avvio. Se ce ne sono di nuove, prima viene salvata una copia del database (si tengono le ultime 5).
  La copia si fa con `VACUUM INTO`, non con `File.Copy`: il database è in **modalità WAL** e i dati recenti (in una prova anche tutto lo schema) possono
  stare solo nel file `-wal`, che copiare il file principale non porta con sé. Vale per qualsiasi copia del database.
- Nuova migrazione:
  `dotnet ef migrations add NomeMigrazione --project EdilManager.Infrastructure --startup-project EdilManager.Desktop`
  (`dotnet-ef` non è installato di default: `dotnet tool install dotnet-ef --version 9.0.* --tool-path <cartella>` e poi si lancia da lì).

## Rilascio e aggiornamento automatico

1. Lavora su `develop` (il branch predefinito del repo su GitHub è `master`), fai commit e push.
2. Crea un tag **a tre numeri** e invialo: `git tag v1.2.0` poi `git push origin v1.2.0`.
   Un tag come `v1.0.0.1` o `v.1.0.2` viene rifiutato (`vpk` accetta solo SemVer a 3 numeri).
3. Il workflow `Release` (tab Actions) compila, impacchetta con `vpk` e crea la Release nello **stesso repo**.
   Usa il token integrato di GitHub (`GITHUB_TOKEN`): non serve nessun token personale né secret.
4. L'app installata legge le Release del repo (`RepoUrl` in `UpdateService.cs`, che deve coincidere con `RELEASES_REPO` nel workflow).

Cose da ricordare:
- Il repo deve restare **pubblico**, altrimenti l'app installata non può leggere le Release senza token.
- La versione dell'app viene dal tag, non dal `.csproj`: per le build locali vale `1.0.0`.
- Icona: `EdilManager.Desktop/Assets/icona.ico` (edificio bianco con gru gialla su blu; PNG a 16, 24, 32, 48, 64, 128, 256 px, con una
  versione semplificata fino a 32 px perché i dettagli non reggono) e `icona.png` a 512 px. È collegata a `ApplicationIcon` nel `.csproj`
  (icona dell'exe), a `Icon` di `MainWindow` (barra del titolo) e a `vpk pack --icon` nel workflow (Setup.exe e collegamenti).
  È stata disegnata con un programma di prova usa e getta (System.Drawing), non salvato nel repo: per cambiarla si parte da `icona.png`
  con un editor di immagini, oppure si ridisegna da zero e si rigenera il `.ico`.
- L'aggiornamento funziona solo con l'app **installata** (da `Setup.exe`), non da Visual Studio né con `dotnet run`.
- Per provarlo: installa una versione, pubblica una versione più alta, riapri l'app installata (verificato con v1.1.0).
- Il `Setup.exe` pesa circa 100 MB (runtime incluso) e non è firmato: Windows può mostrare un avviso al primo avvio.
- Tag da ripulire se vuoi: `v.1.0.2` (errore di battitura, anche sul remoto) e `v1.0.0.1` (non valido).
  `git push origin --delete v.1.0.2` e `git tag -d v.1.0.2 v1.0.0.1`.

## Trappole già incontrate

- MaterialDesign 5: i colori si chiamano `MaterialDesign.Brush.*` (le vecchie chiavi come `PrimaryHueMidBrush` non esistono più).
- `DataGrid`: per allineare a destra una colonna di importi non basta `HorizontalAlignment="Right"` sul `TextBlock` (il `ContentPresenter`
  della cella si restringe al contenuto e il valore resta a sinistra). Servono `HeaderStyle="RightHeader"`, `ElementStyle="RightCell"`
  **e** `CellStyle="RightCellContainer"` (tutti in `App.xaml`).
- `DataGrid`, ordinamento: una colonna legata a un testo già formattato (data `dd/MM/yyyy`, importo «1.000,00 €», «n fatture») ordina per quel testo, e
  l'ordine esce sbagliato. Ogni colonna di date, importi o conteggi deve avere `SortMemberPath` su una **chiave tipizzata della riga** (`DateOnly`, `decimal`,
  `int`...): per convenzione una proprietà con suffisso `Ordine` (`DataOrdine`, `TotaleOrdine`, `ScadenzaOrdine`...) accanto al testo mostrato.
- `DatePicker`: i binding di `DisplayDateStart/End/DisplayDate` a proprietà di sola lettura vanno scritti con `Mode=OneWay`.
- SQLite non sa fare `Sum` né `OrderBy` su `decimal`: si leggono i valori e si sommano in memoria (vedi `DashboardService`).
- Nei progetti WPF `System.IO` non è tra gli using impliciti.
- `FatturaPaParser` tollera i campi mancanti: `FatturaService` controlla che P.IVA, numero e data ci siano.
- `Directory.EnumerateFiles` è "pigro": la scansione parte quando si legge l'elenco, quindi va messa in `Task.Run` (come in
  `FatturaService.ImportaElencoAsync`), altrimenti su cartelle grandi o di rete blocca la finestra e il pulsante «Annulla».
- Il riepilogo IVA del parser (`FatturaPdfParser.Riepilogo`) è una ricerca ricorsiva con tetto di 200.000 passi: senza, un blocco anomalo
  (per esempio pieno di zeri) crescerebbe in modo esponenziale. Gli importi accettati hanno al massimo 15 cifre intere (oltre andrebbe in overflow).
- **Provare l'interfaccia con UI Automation sullo schermo dell'utente**: lo schermo è condiviso con le altre sue finestre (editor, un altro programma, il terminale di
  Claude Code), che possono finire davanti all'app. I clic con `mouse_event` usano coordinate assolute e possono colpire un'altra finestra: preferire i pattern UIA
  (`InvokePattern`, `SelectionItemPattern`, `ValuePattern`) e fotografare con `PrintWindow`; se serve il mouse, controllare prima con `AutomationElement.FromPoint`
  che il punto appartenga al processo dell'app. **Mai `CopyFromScreen`**: copia ciò che c'è sullo schermo, comprese le finestre private dell'utente (browser, client
  SQL...), e la finestra dell'app può non essere dove dice UIA (più monitor). **I dialoghi di MaterialDesign** stanno in una finestra Popup trasparente che
  `PrintWindow` non cattura (la foto mostra solo il velo scuro): si verificano con UIA, cercando per nome i testi e leggendo valore e `IsEnabled` (il dialogo si trova
  anche partendo da `RootElement` filtrando per `ProcessId`). Non scrivere mai con `SendKeys` (va alla finestra attiva, che potrebbe essere il terminale). Gli script `.ps1` non vengono letti come UTF-8: niente lettere accentate nel codice (usare `[char]0x00F9`). Per far partire l'app
  da uno script usare `Start-Process` (con `Process.Start` l'app tiene aperto l'output e il comando non termina).
- **Errori di binding nella finestra Output di Visual Studio** (`System.Windows.Data Error`): per cercarli senza guardare lo schermo basta un programma usa e getta che
  crea le viste fuori schermo (`Left = -30000`, ruota `App.BuildServices` con reflection, `new App().InitializeComponent()`) con un `TraceListener` su
  `PresentationTraceSources.DataBindingSource` (livello `Warning`); includere un binding sbagliato apposta per verificare che l'ascolto funzioni, simulare le
  interazioni (cambio mese, filtri, tendine aperte) perché molti errori nascono solo allora, e controllare che ogni vista si sia materializzata.
  **Risolto (era preesistente):** in Presenze, a ogni cambio di mese, ~100 messaggi `Error 4: Cannot find source for binding ... AncestorType=DataGrid ...
  HorizontalGridLinesBrush / GridLinesVisibility ... DataGridColumnHeader` (nel pannello «Errori di binding» di Visual Studio: due righe con conteggio = numero di
  colonne). Le colonne si ricostruiscono nel code-behind (`Columns.Clear()` + `Add`) e le intestazioni nuove applicavano lo **stile implicito** di MaterialDesign
  (che lega bordo e spessore al `DataGrid` antenato) prima di avere un genitore. Metterci sopra un `HeaderStyle` non basta: lo stile implicito si applica comunque prima.
  Correzione: in `App.xaml` uno stile implicito per `DataGridColumnHeader` con `BorderBrush` = `DividerBrush` e `BorderThickness` = `0,0,0,1` (uguali a tutte le
  griglie dell'app, che hanno `GridLinesVisibility="Horizontal"`); le Presenze (linee anche verticali, `0,0,1,1`) li impostano nelle loro intestazioni
  (`PresenzeView.xaml.cs`). **Attenzione:** quello stile deve basarsi su `{StaticResource MaterialDesignDataGridColumnHeader}`; con `{x:Type DataGridColumnHeader}`,
  nello stesso dizionario, non ritrova lo stile MaterialDesign e le intestazioni perdono padding e altezza (da 16,10 / 38 a 0 / 18). Una griglia nuova con altre
  linee dovrà impostare da sé bordo e spessore delle intestazioni. Verificato misurando le intestazioni di tutte le griglie prima e dopo (identiche) e a zero messaggi.
  **Non fidarsi delle foto per confrontare l'aspetto**: `PrintWindow` su una finestra fuori schermo restituisce un'immagine vuota (due foto vuote risultano «identiche»);
  misurare le proprietà (`BorderThickness`, `Padding`, `ActualHeight`...) di un campione di elementi.
- Se si modifica il codice dal terminale (Git Bash), `sed -i` toglie i backslash dalle espressioni regolari e `\x27` non è un apostrofo
  dentro un file: per il codice con regex o apostrofi usare lo strumento di modifica dei file e ricontrollare il risultato.

## Come è stato verificato

Non ci sono test automatici nel repo. Durante lo sviluppo sono stati usati strumenti usa e getta, non salvati:
un piccolo programma di prova sui servizi (database temporaneo) e un test dell'interfaccia con screenshot.
Per il parser PDF: un programma di prova che legge una cartella di PDF (`C:\Users\Ciuca\Desktop\Fornitori`, fuori dal repo perché
contiene dati reali) e controlla che imponibile + imposta = totale. Senza i corrispondenti XML questo controllo è la "verità" disponibile.
La pubblicazione delle Release da GitHub Actions funziona. L'aggiornamento automatico è stato provato dall'utente con
un'app installata che si è aggiornata alla Release successiva (v1.1.0): il flusso completo funziona.

**Verifica completa sulle 631 fatture reali** (`C:\Users\Ciuca\Downloads\Fornitori`, dicembre 2026), con un programma usa e getta in tre parti:
1. *Controlli esterni al parser*, su ogni PDF, con un'estrazione del testo diversa da quella del parser (le parole di PdfPig): P.IVA con cifra di controllo valida e
   presente nel testo; numero, data (anche uguale al nome del file), tipo documento, totale, scadenza, modalità di pagamento presenti nel testo; fornitore uguale
   alla cartella (tranne dove la cartella ha il nome del «Terzo Intermediario»); la P.IVA dell'azienda mai tra i fornitori ricevuti; CUP uguale ai codici del testo;
   ogni riga con totale, quantità e prezzo presenti nel testo e quantità × prezzo = totale; una cartella = una P.IVA. Tutto passa su 621 fatture (le altre 10
   sono scartate per CUP); eccezione nota: PACI SANDRO, 2 € di bollo (imponibile + imposta ≠ totale).
2. *Importazione vera* in un database temporaneo con archivio attivo: 611 fatture distinte (10 doppioni), 119 fornitori, 13 cantieri, 4.516 righe, 10 scarti; ogni
   fattura nel DB uguale campo per campo a quella letta; archivio 611 + 344 file; reimportazione = nessuna modifica; totali per fornitore, per cantiere, elenco e
   Dashboard coerenti (le note di credito sottraggono ovunque).
3. *Schermate vere* pilotate con UI Automation sul database importato (con i dati azienda): Fatture «599 fatture · totale 1.590.335,65 €», «Emesse (12)», «Scarti (10)»,
   pagina Emesse «12 fatture emesse · totale 655.149,36 €», dettaglio di una emessa («CLIENTE»), 118 fornitori, 13 cantieri. Il doppio clic su una riga si prova con `mouse_event` (UIA non lo offre).
4. *Riclassificazione*: fatture importate senza dati azienda → inserita la P.IVA → diventano emesse → la reimportazione completa il cliente → se la P.IVA cambia tornano ricevute.
Trovati e corretti con questa verifica: archivio con file `(2)` per lo stesso PDF riscaricato; totale della Dashboard che sommava le note di credito invece di sottrarle;
copie negli Scarti «sola lettura» (i PDF scaricati lo sono, e `File.Copy` copia l'attributo): `ScartiService` lo toglie, altrimenti «Elimina» e «Svuota» fallivano.
Nei test su cartelle copiate dall'app ricordarsi che `rm -rf` fallisce sui file di sola lettura: prima `Attributes = Normal` (PowerShell).

Le 12 fatture della cartella «EDILIZIA MATENANA DI CIUCALONI FRANCO» (2023) sono *emesse* dall'azienda (cedente = P.IVA dell'azienda, cliente un privato): vedi «Fatture emesse» sopra.
Con i dati azienda compilati: 599 fatture ricevute (1.590.335,65 €) + 12 emesse (655.149,36 €), 118 fornitori, 13 cantieri; Dashboard, elenco, fornitori e cantieri contano solo le ricevute.

## Idee per i prossimi passi

- Un progetto di test (xUnit) con i controlli fatti a mano sui servizi.
- Schermata per l'import da PEC.
- Controllo all'importazione delle fatture intestate a un'altra azienda, ora che la P.IVA dell'azienda è nota (come avviso, non come blocco, per non rifiutare tutto se la P.IVA è scritta male); aiuterebbe anche a distinguere fornitore e cliente nei PDF non standard.
- Un progetto di test automatici per il parser PDF: i controlli sulle 631 fatture reali (testata, righe, CUP) oggi si fanno con programmi usa e getta fuori dal repo,
  e un cambio al parser delle righe si verifica solo rifacendoli girare a mano.
- Firma del codice dell'installer, per togliere l'avviso di Windows.
- Costo del lavoro per cantiere (serve la paga oraria del dipendente, oggi non c'è).
- Scadenze e documenti dei dipendenti (visita medica, formazione sicurezza, idoneità).
