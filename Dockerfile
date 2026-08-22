# syntax=docker/dockerfile:1
#
# BankOps API — cok asamali (multi-stage) imaj.
#
# KARAR NOTU — neden Alpine degil? Uygulama Turkce kultur ve para birimi bicimlendirmesi
# kullanir (hata mesajlarindaki "40000,00 TRY" gibi). Alpine tabanli .NET imajlari ICU
# icermez ve varsayilan olarak invariant globalization ile calisir; bu, bicimlendirmeyi
# sessizce degistirir. Debian tabanli resmi imaj tam ICU tasir. Birkac yuz MB'lik fark,
# "sayilar uretimde farkli goruluyor" hatasindan ucuzdur.
# (Directory.Build.props zaten InvariantGlobalization=false diyor — imaj bunu desteklemeli.)

# ---------------------------------------------------------------- 1) derleme
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

# Once YALNIZCA proje dosyalari kopyalanir: kaynak kod degistiginde NuGet restore
# katmani onbellekten gelir. Aksi halde tek satirlik bir degisiklik tum paketleri
# yeniden indirtirdi.
COPY Directory.Build.props Directory.Build.targets Directory.Packages.props ./

COPY src/Shared/Kernel/BankOps.Shared.Kernel.csproj                     src/Shared/Kernel/
COPY src/Shared/Contracts/BankOps.Shared.Contracts.csproj               src/Shared/Contracts/
COPY src/Shared/Infrastructure/BankOps.Shared.Infrastructure.csproj     src/Shared/Infrastructure/
COPY src/Modules/Identity/BankOps.Modules.Identity.csproj               src/Modules/Identity/
COPY src/Modules/Ledger/BankOps.Modules.Ledger.csproj                   src/Modules/Ledger/
COPY src/Modules/Approval/BankOps.Modules.Approval.csproj               src/Modules/Approval/
COPY src/Modules/Loan/BankOps.Modules.Loan.csproj                       src/Modules/Loan/
COPY src/Modules/Compliance/BankOps.Modules.Compliance.csproj           src/Modules/Compliance/
COPY src/Modules/BatchOps/BankOps.Modules.BatchOps.csproj               src/Modules/BatchOps/
COPY src/Modules/Audit/BankOps.Modules.Audit.csproj                     src/Modules/Audit/
COPY src/Modules/Notification/BankOps.Modules.Notification.csproj       src/Modules/Notification/
COPY src/Api/BankOps.Api/BankOps.Api.csproj                             src/Api/BankOps.Api/

# Cozum dosyasi degil API projesi restore edilir: test projeleri imaja hic girmez
# (modul projeleri zaten ProjectReference zinciriyle gelir).
RUN dotnet restore src/Api/BankOps.Api/BankOps.Api.csproj

COPY src/ src/

RUN dotnet publish src/Api/BankOps.Api/BankOps.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish

# ---------------------------------------------------------------- 2) calistirma
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true

EXPOSE 8080

# curl YALNIZCA saglik kontrolu icin: compose'un `depends_on: service_healthy` kurali
# olmadan frontend, API'nin migration + seed'i bitmeden ayaga kalkar ve kullanici ilk
# acilista 502 gorur. Alternatif (saglik kontrolunu tamamen atlamak) daha kucuk bir imaj
# verir ama "ilk acilista bozuk gorunen sistem" bedeliyle gelir.
RUN apt-get update \
    && apt-get install --no-install-recommends -y curl \
    && rm -rf /var/lib/apt/lists/*

# Root olmayan kullanici: resmi imaj `app` kullanicisini hazir getirir.
# Serilog dosya sink'i logs/ altina yazar, bu yuzden dizinin sahibi olmasi gerekir.
RUN mkdir -p /app/logs && chown -R app:app /app
USER app

COPY --from=build --chown=app:app /app/publish ./

ENTRYPOINT ["dotnet", "BankOps.Api.dll"]
