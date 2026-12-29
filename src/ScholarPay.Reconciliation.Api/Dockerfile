# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ScholarPay.Shared/ScholarPay.Shared.csproj src/ScholarPay.Shared/
COPY src/ScholarPay.Reconciliation.Api/ScholarPay.Reconciliation.Api.csproj src/ScholarPay.Reconciliation.Api/

RUN dotnet restore src/ScholarPay.Reconciliation.Api/ScholarPay.Reconciliation.Api.csproj

COPY src/ScholarPay.Shared/ src/ScholarPay.Shared/
COPY src/ScholarPay.Reconciliation.Api/ src/ScholarPay.Reconciliation.Api/

RUN dotnet publish src/ScholarPay.Reconciliation.Api/ScholarPay.Reconciliation.Api.csproj \
	-c Release \
	--no-restore \
	-o /app/publish \
	/p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
	DOTNET_EnableDiagnostics=0

EXPOSE 8080

COPY --from=build /app/publish ./

USER $APP_UID
ENTRYPOINT ["dotnet", "ScholarPay.Reconciliation.Api.dll"]
