<#
.SYNOPSIS
    BankOps uctan uca duman testi (smoke test).

.DESCRIPTION
    Calisan bir BankOps API'sine karsi su akisi dogrular:
      1.  Kimlik dogrulama (JWT)
      2.  Para yatirma
      3.  Idempotency - ayni requestId ile tekrar gonderim yeni kayit URETMEZ
      4.  Esik ustu transfer -> fon bloke + maker-checker kuyruguna dusme
      5.  Gorevler ayriligi - islemi yapan onaylayamaz
      6.  Sube muduru onayi -> transferin gerceklesmesi
      6b. Bildirim gelen kutusu - SignalR baglantisi ACILMADAN kalici bildirim + okundu
      7.  Event replay ile projeksiyon dogrulamasi
      8.  Gun sonu (faiz tahakkuku + mutabakat + ozet rapor)
      9.  Denetim izi
      10. Outbox saglik kontrolu - hicbir integration event kaybolmadi / takilmadi
      11. Audit log degistirilemezligi (veritabani trigger'i)

    Bir kontrol basarisiz olursa script hata firlatir (exit code != 0),
    boylece CI icinde de kullanilabilir.

    NOT: Dosya bilincli olarak SADECE ASCII karakter icerir. Windows PowerShell 5.1
    BOM'suz .ps1 dosyalarini ANSI olarak okur; Turkce karakter veya uzun tire
    kullanilsaydi parse hatasi olusurdu.

.PARAMETER BaseUrl
    API kok adresi. Varsayilan: http://localhost:5183

.PARAMETER PostgresContainer
    Audit trigger testi icin kullanilan docker container adi.
    Bos birakilirsa 12. adim atlanir.

.EXAMPLE
    ./scripts/smoke-test.ps1
    ./scripts/smoke-test.ps1 -BaseUrl http://localhost:5183
#>

[CmdletBinding()]
param(
    [string] $BaseUrl = 'http://localhost:5183',
    [string] $PostgresContainer = 'bankops-postgres'
)

$ErrorActionPreference = 'Stop'
$api = "$BaseUrl/api/v1"
$password = 'BankOps!2025'

function Write-Step([string] $text) {
    Write-Host ''
    Write-Host "=== $text ===" -ForegroundColor Cyan
}

function Write-Ok([string] $text) {
    Write-Host "  $text" -ForegroundColor Green
}

function Write-Line([string] $text) {
    Write-Host "  $text"
}

<#
    Hata yanitinin GOVDESINI okur.
    Windows PowerShell 5.1, `ErrorDetails.Message` alanini yalnizca tanidigi icerik
    tiplerinde doldurur; ProblemDetails yanitlari `application/problem+json` ile geldigi
    icin bu alan bos kalabilir. O durumda govde dogrudan yanit akisindan okunur.
#>
function Read-ErrorBody($errorRecord) {
    if ($errorRecord.ErrorDetails -and $errorRecord.ErrorDetails.Message) {
        return $errorRecord.ErrorDetails.Message
    }

    $response = $errorRecord.Exception.Response
    if (-not $response) { return $null }

    try {
        $stream = $response.GetResponseStream()
        if ($stream.CanSeek) { $stream.Position = 0 }
        $reader = New-Object System.IO.StreamReader($stream)
        try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
    } catch {
        return $null
    }
}

function Connect-BankOps([string] $userName) {
    $body = @{ userName = $userName; password = $password } | ConvertTo-Json
    $response = Invoke-RestMethod -Uri "$api/auth/login" -Method Post -ContentType 'application/json' -Body $body
    return @{ Authorization = "Bearer $($response.accessToken)" }
}

<#
    Moduller arasi tepkiler transactional outbox uzerinden ASENKRON teslim edilir:
    onay verildiginde karar aninda kalicilasir, transferin defterde islenmesi ise
    arka plandaki dispatcher tarafindan (tipik olarak milisaniyeler icinde) yapilir.
    Bu yuzden sabit bir bekleme yerine KOSUL yoklanir.
#>
function Wait-For([scriptblock] $condition, [string] $description, [int] $timeoutSeconds = 20) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)

    while ((Get-Date) -lt $deadline) {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 250
    }

    throw "ZAMAN ASIMI ($timeoutSeconds sn): $description"
}

# --------------------------------------------------------------------- 1
Write-Step '1) Giris: gise.kadikoy (Teller)'
$teller = Connect-BankOps 'gise.kadikoy'
Write-Line 'Giris basarili.'

# --------------------------------------------------------------------- 2
Write-Step '2) Subedeki hesaplar'
$accounts = Invoke-RestMethod -Uri "$api/ledger/accounts" -Headers $teller
foreach ($account in $accounts) {
    Write-Line ('{0}  {1,-28} {2,14:N2} {3}' -f $account.accountNumber, $account.ownerName, $account.balance, $account.status)
}

# Hesaplar isimle degil seed'in deterministik hesap numarasiyla bulunur: musteri adlari
# Turkce karakter tasir (Ayse -> Ay\u015fe), bu dosya ise bilincli olarak yalnizca ASCII'dir.
$source = $accounts | Where-Object { $_.accountNumber -eq 'TR1000000000001' } | Select-Object -First 1
$target = $accounts | Where-Object { $_.accountNumber -eq 'TR1000000000002' } | Select-Object -First 1

if (-not $source -or -not $target) { throw 'Demo hesaplari bulunamadi. Seed calisti mi?' }

# --------------------------------------------------------------------- 3
Write-Step '3) Para yatirma: 100.000 TL'
$depositBody = @{
    requestId = "smoke-deposit-$([guid]::NewGuid())"
    accountId = $source.accountId
    amount    = 100000
    currency  = 'TRY'
    reference = 'Smoke test yatirma'
} | ConvertTo-Json

$deposit = Invoke-RestMethod -Uri "$api/ledger/transactions/deposit" -Method Post -Headers $teller -ContentType 'application/json' -Body $depositBody
Write-Line ('bakiye={0:N2}  idempotentReplay={1}' -f $deposit.balance, $deposit.wasIdempotentReplay)

# --------------------------------------------------------------------- 4
Write-Step '4) AYNI requestId ile tekrar gonderim (idempotency)'
$replay = Invoke-RestMethod -Uri "$api/ledger/transactions/deposit" -Method Post -Headers $teller -ContentType 'application/json' -Body $depositBody
Write-Line ('bakiye={0:N2}  idempotentReplay={1}' -f $replay.balance, $replay.wasIdempotentReplay)

if ($replay.balance -ne $deposit.balance) { throw 'IDEMPOTENCY IHLALI: tekrar gonderim bakiyeyi degistirdi.' }
if (-not $replay.wasIdempotentReplay) { throw 'IDEMPOTENCY IHLALI: tekrar gonderim yeni islem olarak islendi.' }
Write-Ok 'Bakiye degismedi - tekrar gonderim yeni event uretmedi.'

# --------------------------------------------------------------------- 5
Write-Step '5) Esik ustu transfer: 75.000 TL (esik 50.000)'
$transferBody = @{
    requestId     = "smoke-transfer-$([guid]::NewGuid())"
    fromAccountId = $source.accountId
    toAccountId   = $target.accountId
    amount        = 75000
    currency      = 'TRY'
    reference     = 'Smoke test havale'
} | ConvertTo-Json

$transfer = Invoke-RestMethod -Uri "$api/ledger/transactions/transfer" -Method Post -Headers $teller -ContentType 'application/json' -Body $transferBody
Write-Line ('outcome={0}  gereken rol={1}' -f $transfer.outcome, $transfer.requiredApproverRole)
Write-Line ('defter bakiyesi={0:N2}  kullanilabilir={1:N2}' -f $transfer.sourceBalance, $transfer.sourceAvailableBalance)

if ($transfer.outcome -ne 'PendingApproval') { throw 'Esik ustu transfer onaya dusmedi.' }
if ($transfer.sourceBalance -ne $deposit.balance) { throw 'Onay beklerken defter bakiyesi degisti.' }
Write-Ok 'Fon bloke edildi; defter bakiyesi henuz degismedi.'

# --------------------------------------------------------------------- 6
Write-Step '6) Gorevler ayriligi: islemi yapan onaylamaya calisiyor'
$manager = Connect-BankOps 'mudur.kadikoy'

# Onay talebi, blokeyle AYNI transaction'da outbox'a yazilir ve kuyruga kisa bir sure
# sonra duser (bkz. README > "Approval - Ledger sirasi"). Bu yuzden kosul yoklanir.
$request = $null
Wait-For {
    $pending = Invoke-RestMethod -Uri "$api/approvals/pending" -Headers $manager
    $script:request = $pending | Where-Object { $_.referenceId -eq $transfer.transactionId } | Select-Object -First 1
    $null -ne $script:request
} 'onay talebinin karar kuyruguna dusmesi'

$request = $script:request
Write-Line ('kuyrukta: {0}' -f $request.summary)

$selfApprovalRejected = $false
try {
    Invoke-RestMethod -Uri "$api/approvals/$($request.approvalRequestId)/approve" -Method Post -Headers $teller `
        -ContentType 'application/json' -Body (@{ comment = 'kendim onayliyorum' } | ConvertTo-Json) | Out-Null
} catch {
    $selfApprovalRejected = $true
    $status = 0
    if ($_.Exception.Response) { $status = [int] $_.Exception.Response.StatusCode }
    Write-Ok "reddedildi (HTTP $status) - islemi baslatan kullanici onaylayamaz."
}

if (-not $selfApprovalRejected) { throw 'GUVENLIK IHLALI: islemi baslatan kullanici onaylayabildi!' }

# --------------------------------------------------------------------- 7
Write-Step '7) Sube muduru onayliyor'
Invoke-RestMethod -Uri "$api/approvals/$($request.approvalRequestId)/approve" -Method Post -Headers $manager `
    -ContentType 'application/json' -Body (@{ comment = 'Uygundur' } | ConvertTo-Json) | Out-Null
Write-Line 'Onaylandi.'

# Onay karari ile transferin defterde islenmesi ayri transaction'lardir (outbox).
Wait-For {
    $current = Invoke-RestMethod -Uri "$api/ledger/accounts/$($source.accountId)" -Headers $teller
    $current.heldAmount -eq 0
} 'onay sonrasi bloke tutarin serbest birakilmasi'

Write-Ok 'Onay kararindan sonra defter tarafi outbox uzerinden islendi.'

# --------------------------------------------------------------------- 8
Write-Step '8) Onay sonrasi bakiyeler'
$after = Invoke-RestMethod -Uri "$api/ledger/accounts" -Headers $teller
foreach ($account in ($after | Where-Object { $_.accountId -eq $source.accountId -or $_.accountId -eq $target.accountId })) {
    Write-Line ('{0,-28} bakiye={1,14:N2}  bloke={2,10:N2}  kullanilabilir={3,14:N2}' -f `
        $account.ownerName, $account.balance, $account.heldAmount, $account.availableBalance)
}

$sourceAfter = $after | Where-Object { $_.accountId -eq $source.accountId } | Select-Object -First 1
if ($sourceAfter.heldAmount -ne 0) { throw 'Onay sonrasi bloke tutar serbest birakilmadi.' }
Write-Ok 'Bloke cozuldu, transfer gerceklesti.'

# --------------------------------------------------------------------- 8b
Write-Step '8b) Bildirim gelen kutusu (SignalR baglantisi ACILMADAN)'

# Bu adim hicbir WebSocket acmaz - tam da baglantisi olmayan kullanicinin durumu.
# Bildirim yalnizca anlik yayin olsaydi burada hicbir sey bulunamazdi. Kayit yayindan
# ONCE yazildigi icin, kaciran kullanici da gorur.
$inboxItem = $null
Wait-For {
    $current = Invoke-RestMethod -Uri "$api/notifications?take=200" -Headers $manager
    $script:inboxItem = $current.items |
        Where-Object { $_.referenceId -eq $request.approvalRequestId -and $_.kind -eq 'approval.pending' } |
        Select-Object -First 1
    $null -ne $script:inboxItem
} 'onay bildiriminin mudurun gelen kutusuna dusmesi'

$inboxItem = $script:inboxItem
if ($inboxItem.isRead) { throw 'Yeni gelen bildirim okunmus gorunuyor.' }

$inboxBefore = Invoke-RestMethod -Uri "$api/notifications?take=200" -Headers $manager
Write-Line ('gelen kutusu: {0} bildirim, {1} okunmamis' -f @($inboxBefore.items).Count, $inboxBefore.unreadCount)

Invoke-RestMethod -Uri "$api/notifications/$($inboxItem.notificationId)/read" -Method Post -Headers $manager | Out-Null
$inboxAfter = Invoke-RestMethod -Uri "$api/notifications?take=200" -Headers $manager

if ($inboxAfter.unreadCount -ne ($inboxBefore.unreadCount - 1)) {
    throw ('Okundu isaretleme rozeti dusurmedi: {0} -> {1}' -f $inboxBefore.unreadCount, $inboxAfter.unreadCount)
}

# Baskasinin bildirimi okunamaz - "yetkiniz yok" degil "bulunamadi" doner.
$foreignReadRejected = $false
try {
    Invoke-RestMethod -Uri "$api/notifications/$($inboxItem.notificationId)/read" -Method Post -Headers $teller | Out-Null
} catch {
    $foreignReadRejected = $true
}

if (-not $foreignReadRejected) { throw 'GUVENLIK IHLALI: baska kullanicinin bildirimi okundu isaretlenebildi!' }

Write-Ok ('Bildirim kalici: rozet {0} -> {1}, baskasinin bildirimi erisilemez.' -f `
    $inboxBefore.unreadCount, $inboxAfter.unreadCount)

# --------------------------------------------------------------------- 9
Write-Step '9) Event replay ile projeksiyon dogrulamasi'
$compliance = Connect-BankOps 'uyum'
$replayReport = Invoke-RestMethod -Uri "$api/ledger/accounts/$($source.accountId)/replay" -Headers $compliance
Write-Line ('event={0}  projeksiyon={1:N2}  replay={2:N2}  tutarli={3}' -f `
    $replayReport.eventCount, $replayReport.projectedBalance, $replayReport.replayedBalance, $replayReport.isConsistent)

foreach ($event in $replayReport.events) {
    Write-Line ('  v{0,-3} {1,-26} {2}' -f $event.version, $event.eventType, $event.summary)
}

if (-not $replayReport.isConsistent) { throw 'PROJEKSIYON SAPMASI: replay bakiyesi projeksiyondan farkli.' }
Write-Ok 'Projeksiyon event replay ile birebir ayni.'

# --------------------------------------------------------------------- 9b
Write-Step '9b) Ters kayit: hatali islem silinmeden duzeltilir'

$wrongDepositBody = @{
    requestId = "smoke-wrong-deposit-$([guid]::NewGuid())"
    accountId = $source.accountId
    amount    = 4321
    currency  = 'TRY'
    reference = 'Hatali tutar (ters kayit testi)'
} | ConvertTo-Json

$wrongDeposit = Invoke-RestMethod -Uri "$api/ledger/transactions/deposit" -Method Post -Headers $teller `
    -ContentType 'application/json' -Body $wrongDepositBody

$balanceBeforeReversal = $replayReport.projectedBalance
Write-Line ('hatali yatirma sonrasi bakiye={0:N2}' -f $wrongDeposit.balance)

$reversalBody = @{
    requestId = "smoke-reversal-$([guid]::NewGuid())"
    reason    = 'Gise hatasi: tutar yanlis girildi'
} | ConvertTo-Json

$reversal = Invoke-RestMethod -Uri "$api/ledger/transactions/$($wrongDeposit.transactionId)/reverse" `
    -Method Post -Headers $teller -ContentType 'application/json' -Body $reversalBody

Write-Line ('ters kayit talebi olustu: tutar={0:N2} gereken rol={1}' -f $reversal.amount, $reversal.requiredApproverRole)

if ($reversal.requiredApproverRole -ne 'BranchManager') { throw 'Ters kayit onaya dusmedi.' }

# Ters kayit onaya duser; onaydan once defter DEGISMEZ.
$beforeApproval = Invoke-RestMethod -Uri "$api/ledger/accounts/$($source.accountId)" -Headers $teller
if ($beforeApproval.balance -ne $wrongDeposit.balance) { throw 'Ters kayit onaydan once deftere islendi!' }

Wait-For {
    $pendingReversals = Invoke-RestMethod -Uri "$api/approvals/pending" -Headers $manager
    $null -ne ($pendingReversals | Where-Object { $_.approvalRequestId -eq $reversal.approvalRequestId })
} 'ters kayit talebinin karar kuyruguna dusmesi'

Invoke-RestMethod -Uri "$api/approvals/$($reversal.approvalRequestId)/approve" -Method Post -Headers $manager `
    -ContentType 'application/json' -Body (@{ comment = 'Gise hatasi dogrulandi' } | ConvertTo-Json) | Out-Null

Wait-For {
    $current = Invoke-RestMethod -Uri "$api/ledger/accounts/$($source.accountId)" -Headers $teller
    $current.balance -eq $balanceBeforeReversal
} 'ters kaydin deftere islenmesi'

$statement = Invoke-RestMethod -Uri "$api/ledger/accounts/$($source.accountId)/statement?take=10" -Headers $teller
$reversalLine = $statement.lines | Where-Object { $_.movementType -eq 'Reversal' } | Select-Object -First 1
$originalLine = $statement.lines | Where-Object { $_.transactionId -eq $wrongDeposit.transactionId } | Select-Object -First 1

if (-not $reversalLine) { throw 'Ters kayit satiri ekstrede bulunamadi.' }
if (-not $originalLine) { throw 'Orijinal hatali kayit ekstreden SILINMIS - event sourcing ihlali!' }

Write-Ok ('Bakiye {0:N2} degerine dondu; hem hatali kayit hem duzeltmesi ekstrede duruyor.' -f $balanceBeforeReversal)

# --------------------------------------------------------------------- 10
Write-Step '10) Gun sonu (BackOffice)'
$backOffice = Connect-BankOps 'operasyon'
$endOfDay = Invoke-RestMethod -Uri "$api/operations/end-of-day/run" -Method Post -Headers $backOffice -ContentType 'application/json' -Body '{}'
Write-Line ('durum={0}  sure={1}' -f $endOfDay.status, $endOfDay.duration)

foreach ($step in $endOfDay.steps) {
    $flag = if ($step.succeeded) { 'OK  ' } else { 'HATA' }
    Write-Line ('[{0}] {1,-26} {2}' -f $flag, $step.name, $step.outcome)
}

if ($endOfDay.summary -and -not $endOfDay.summary.isBalanced) { throw 'MUTABAKAT SAPMASI: borc != alacak.' }
if ($endOfDay.summary) {
    Write-Ok ('Mutabakat dengeli: borc {0:N2} = alacak {1:N2}' -f $endOfDay.summary.totalDebits, $endOfDay.summary.totalCredits)
}

# --------------------------------------------------------------------- 11
Write-Step '11) Denetim izi (son 8 kayit)'
$auditPage = Invoke-RestMethod -Uri "$api/audit/log?take=8" -Headers $compliance
foreach ($entry in $auditPage.items) {
    $occurred = [datetime] $entry.occurredAtUtc
    Write-Line ('{0:HH:mm:ss} {1,-12} {2,-34} {3}' -f $occurred, $entry.module, $entry.eventType, $entry.summary)
}

# --------------------------------------------------------------------- 12
if ($PostgresContainer) {
    Write-Step '12) Outbox saglik kontrolu (teslim edilemeyen mesaj var mi?)'

    $outboxSql = "SELECT COALESCE(SUM(CASE WHEN status = 2 THEN 1 ELSE 0 END), 0) AS abandoned, " +
                 "COALESCE(SUM(CASE WHEN status = 0 AND attempt_count > 0 THEN 1 ELSE 0 END), 0) AS retrying, " +
                 "COUNT(*) AS total FROM outbox.outbox_messages;"

    $outboxRow = (docker exec $PostgresContainer psql -U bankops -d bankops -t -A -F '|' -c $outboxSql | Out-String).Trim()
    $parts = $outboxRow -split '\|'

    Write-Line ("toplam={0}  yeniden deneniyor={1}  teslim edilemedi={2}" -f $parts[2], $parts[1], $parts[0])

    if ([int] $parts[0] -ne 0) { throw "OUTBOX: $($parts[0]) mesaj teslim edilemedi (dead letter)." }
    if ([int] $parts[1] -ne 0) { throw "OUTBOX: $($parts[1]) mesaj yeniden deneme kuyrugunda takili." }
    if ([int] $parts[2] -eq 0) { throw 'OUTBOX: hic mesaj yazilmamis - outbox devrede degil.' }

    Write-Ok 'Tum integration event ler outbox uzerinden tek denemede teslim edildi.'
}

# --------------------------------------------------------------------- 12b
# Ayni gercek iki kaynaktan sorulur: SQL (yukarida) ve yonetim ucu. Ucun SQL ile
# ayni sayiyi vermesi, dead-letter ekraninin gercekten kuyruga baktiginin kanitidir.
Write-Step '12b) Dead-letter yonetim ucu (BackOffice)'
$deadLetters = Invoke-RestMethod -Uri "$api/operations/outbox/dead-letters?take=50" -Headers $backOffice
Write-Line ('dead letter={0}  kuyrukta bekleyen={1}' -f $deadLetters.totalCount, $deadLetters.pendingCount)

if ($deadLetters.totalCount -ne 0) { throw "DEAD LETTER: $($deadLetters.totalCount) mesaj teslim edilemedi." }
if ($deadLetters.items.Count -ne 0) { throw 'DEAD LETTER: sayac 0 ama liste dolu - uc tutarsiz.' }

# Yetki: gise gorevlisi bu yuzeye erisemez (kontrol ekranin gizlenmesinde degil policy'de).
$forbidden = $false
try {
    Invoke-RestMethod -Uri "$api/operations/outbox/dead-letters" -Headers $teller | Out-Null
} catch {
    if ($_.Exception.Response.StatusCode.value__ -eq 403) { $forbidden = $true }
}
if (-not $forbidden) { throw 'YETKI: gise gorevlisi dead-letter ucuna erisebildi.' }

Write-Ok 'Dead-letter ucu kuyrukla ayni sayiyi verdi; yetkisiz erisim 403 ile reddedildi.'

# --------------------------------------------------------------------- 12c
# Keyset sayfalama: imlecle yurumek, tek seferde okumakla AYNI diziyi vermeli.
# Offset olsaydi araya giren yeni audit satirlari pencereyi kaydirir ve satirlar
# tekrarlanir ya da atlanirdi.
Write-Step '12c) Keyset sayfalama (denetim izi + ekstre)'

$reference = (Invoke-RestMethod -Uri "$api/audit/log?take=6" -Headers $compliance).items
$firstPage = Invoke-RestMethod -Uri "$api/audit/log?take=3" -Headers $compliance

if (-not $firstPage.nextCursor) { throw 'SAYFALAMA: ilk sayfa imlec dondurmedi.' }

$encodedCursor = [uri]::EscapeDataString($firstPage.nextCursor)
$secondPage = Invoke-RestMethod -Uri "$api/audit/log?take=3&cursor=$encodedCursor" -Headers $compliance

$walked = @($firstPage.items) + @($secondPage.items)
$walkedIds = ($walked | ForEach-Object { $_.id }) -join ','
$referenceIds = ($reference | ForEach-Object { $_.id }) -join ','

Write-Line ("tek seferde={0}  imlecle={1}" -f $reference.Count, $walked.Count)

if ($walkedIds -ne $referenceIds) {
    throw "SAYFALAMA: imlecle yurumek farkli dizi verdi. Beklenen [$referenceIds], gelen [$walkedIds]."
}

# Ekstrede yuruyen bakiye sayfa sinirinda kopmamali: her satirin bakiyesi,
# bir ustundekinin etkisi geri alinmis halidir.
$stmtFirst = Invoke-RestMethod -Uri "$api/ledger/accounts/$($source.accountId)/statement?take=2" -Headers $teller
if (-not $stmtFirst.nextCursor) { throw 'SAYFALAMA: ekstre imlec dondurmedi.' }

$stmtCursor = [uri]::EscapeDataString($stmtFirst.nextCursor)
$stmtSecond = Invoke-RestMethod -Uri "$api/ledger/accounts/$($source.accountId)/statement?take=2&cursor=$stmtCursor" -Headers $teller

$allLines = @($stmtFirst.lines) + @($stmtSecond.lines)

if ([decimal] $allLines[0].runningBalance -ne [decimal] $stmtFirst.closingBalance) {
    throw 'SAYFALAMA: ekstrenin ust satiri kapanis bakiyesiyle uyusmuyor.'
}

for ($i = 0; $i -lt $allLines.Count - 1; $i++) {
    $expected = [decimal] $allLines[$i].runningBalance - [decimal] $allLines[$i].balanceImpact
    if ($expected -ne [decimal] $allLines[$i + 1].runningBalance) {
        throw "SAYFALAMA: yuruyen bakiye zinciri $i. satirda koptu."
    }
}

# Bozuk imlec sessizce yanlis sayfa dondurmemeli.
$cursorRejected = $false
try {
    Invoke-RestMethod -Uri "$api/audit/log?cursor=bu-bir-imlec-degil" -Headers $compliance | Out-Null
} catch {
    if ($_.Exception.Response.StatusCode.value__ -eq 400) { $cursorRejected = $true }
}
if (-not $cursorRejected) { throw 'SAYFALAMA: bozuk imlec reddedilmedi.' }

Write-Ok 'Imlecle yurumek tek seferde okumakla ayni diziyi verdi; bakiye zinciri sayfa sinirinda korundu.'

# --------------------------------------------------------------------- 13
if ($PostgresContainer) {
    Write-Step '13) Audit log degistirilemezligi (veritabani trigger)'
    $sql = 'UPDATE audit.audit_log SET summary = ''MANIPULE EDILDI'' WHERE id = (SELECT MIN(id) FROM audit.audit_log);'

    # Windows PowerShell 5.1, native bir komutun stderr ciktisini ErrorRecord'a sarar ve
    # $ErrorActionPreference='Stop' altinda sonlandirici hataya cevirir. Burada hata
    # BEKLENEN sonuctur (trigger UPDATE'i reddetmeli), bu yuzden tercihi gecici olarak gevsetiyoruz.
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $output = (docker exec $PostgresContainer psql -U bankops -d bankops -v ON_ERROR_STOP=1 -c $sql 2>&1 | Out-String)
    $psqlExitCode = $LASTEXITCODE
    $ErrorActionPreference = $previousPreference

    if ($psqlExitCode -ne 0 -and $output -match 'append-only') {
        Write-Ok "UPDATE veritabani tarafindan reddedildi (psql exit $psqlExitCode, append-only)."
    } else {
        throw "AUDIT DEGISTIRILEBILIR: trigger calismadi (exit $psqlExitCode). Cikti: $output"
    }
}

# --------------------------------------------------------------------- 13b
# Sessiz yenileme akisi. 14. adimdan ONCE: /auth/refresh giris ucuyla AYNI hiz kovasini
# paylasir, sonra calistirilsaydi 429 alirdi.
Write-Step '13b) Oturum yenileme (refresh token rotasyonu)'

$loginBody = @{ userName = 'gise.kadikoy'; password = $password } | ConvertTo-Json
$session = Invoke-RestMethod -Uri "$api/auth/login" -Method Post -ContentType 'application/json' -Body $loginBody

if (-not $session.refreshToken) { throw 'REFRESH: giris yaniti refresh token tasimiyor.' }
if ($session.refreshToken -like '*.*') { throw 'REFRESH: refresh token JWT gibi gorunuyor - ham bilet olmali.' }

$refreshBody = @{ refreshToken = $session.refreshToken } | ConvertTo-Json
$renewed = Invoke-RestMethod -Uri "$api/auth/refresh" -Method Post -ContentType 'application/json' -Body $refreshBody

if ($renewed.refreshToken -eq $session.refreshToken) { throw 'REFRESH: bilet rotasyona ugramadi.' }

# Yeni access token gercekten calismali.
$renewedHeaders = @{ Authorization = "Bearer $($renewed.accessToken)" }
$profile = Invoke-RestMethod -Uri "$api/auth/me" -Headers $renewedHeaders
if ($profile.userName -ne 'gise.kadikoy') { throw 'REFRESH: yeni access token calismadi.' }

Write-Line ('yeni access token calisti (kullanici={0}); bilet rotasyona ugradi' -f $profile.userName)

# Kullanilmis bilet ikinci kez sunulursa: hem reddedilir hem TUM zincir dusurulur.
$reuseRejected = $false
try {
    Invoke-RestMethod -Uri "$api/auth/refresh" -Method Post -ContentType 'application/json' -Body $refreshBody | Out-Null
} catch {
    if ($_.Exception.Response.StatusCode.value__ -eq 403) { $reuseRejected = $true }
}
if (-not $reuseRejected) { throw 'REFRESH: kullanilmis bilet ikinci kez kabul edildi.' }

$chainDropped = $false
$renewedBody = @{ refreshToken = $renewed.refreshToken } | ConvertTo-Json
try {
    Invoke-RestMethod -Uri "$api/auth/refresh" -Method Post -ContentType 'application/json' -Body $renewedBody | Out-Null
} catch {
    if ($_.Exception.Response.StatusCode.value__ -eq 403) { $chainDropped = $true }
}
if (-not $chainDropped) { throw 'REFRESH: yeniden kullanim tespit edildi ama zincir dusurulmedi.' }

Write-Ok 'Rotasyon calisti; kullanilmis bilet reddedildi ve tum zincir dusuruldu.'

# --------------------------------------------------------------------- 14
# EN SONA birakildi: giris siniri IP basinadir ve bilerek tuketilir. Onceki adimlar
# bu noktadan sonra giris yapmaz. Gelistirme ayarinda pencere 30 saniyedir, yani
# script bu adimdan ~30 saniye sonra yeniden kosulabilir (bkz. appsettings.Development.json).
Write-Step '14) Istek hizi siniri (giris ucu)'

$limited = $null
$body = '{"userName":"hiz-siniri-testi-kullanicisi","password":"yanlis"}'

for ($attempt = 1; $attempt -le 45 -and -not $limited; $attempt++) {
    try {
        Invoke-RestMethod -Uri "$api/auth/login" -Method Post -ContentType 'application/json' -Body $body | Out-Null
    } catch {
        $status = $_.Exception.Response.StatusCode.value__
        if ($status -eq 429) { $limited = $_ }
    }
}

if (-not $limited) { throw 'RATE LIMIT: 45 denemede sinir devreye girmedi.' }

$retryAfter = $limited.Exception.Response.Headers['Retry-After']

$rawProblem = Read-ErrorBody $limited
if (-not $rawProblem) { throw 'RATE LIMIT: 429 yaniti govdesiz geldi - hata sozlesmesi ihlal edildi.' }

$problem = $rawProblem | ConvertFrom-Json

Write-Line ('429 alindi. errorCode={0}  errorType={1}  Retry-After={2}' -f $problem.errorCode, $problem.errorType, $retryAfter)

if ($problem.errorCode -ne 'api.rate_limit.exceeded') {
    throw "RATE LIMIT: hata sozlesmesi ihlal edildi. errorCode=$($problem.errorCode)"
}
if ($problem.errorType -ne 'TooManyRequests') { throw 'RATE LIMIT: errorType yanlis.' }
if (-not $retryAfter) { throw 'RATE LIMIT: Retry-After basligi yok - istemci ne kadar bekleyecegini bilemez.' }

# Para hareketi ucu AYRI bir kota kullanir: giris kotasi bitse de gise calismaya devam eder.
$stillWorking = Invoke-RestMethod -Uri "$api/ledger/accounts/$($source.accountId)" -Headers $teller
if (-not $stillWorking.accountNumber) { throw 'RATE LIMIT: giris kotasi para hareketi kotasini da tuketti.' }

Write-Ok '429 sozlesmeye uygun dondu; giris kotasinin tukenmesi oturum acmis kullaniciyi etkilemedi.'

Write-Host ''
Write-Host 'SMOKE TEST TAMAM - tum kontroller gecti.' -ForegroundColor Green

# psql'in (beklenen) hata cikis kodu $LASTEXITCODE'da asili kalmasin: CI icin acikca 0 don.
exit 0
