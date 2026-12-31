# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ScholarPay.Shared/ScholarPay.Shared.csproj src/ScholarPay.Shared/
COPY src/ScholarPay.Billing.Api/ScholarPay.Billing.Api.csproj src/ScholarPay.Billing.Api/

RUN dotnet restore src/ScholarPay.Billing.Api/ScholarPay.Billing.Api.csproj

COPY src/ScholarPay.Shared/ src/ScholarPay.Shared/
COPY src/ScholarPay.Billing.Api/ src/ScholarPay.Billing.Api/

RUN dotnet publish src/ScholarPay.Billing.Api/ScholarPay.Billing.Api.csproj \
	-c Release \
	--no-restore \
	-o /app/publish \
	/p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
	DOTNET_EnableDiagnostics=0

EXPOSE 8080

COPY --from=build /app/publish ./

USER $APP_UID
ENTRYPOINT ["dotnet", "ScholarPay.Billing.Api.dll"]
