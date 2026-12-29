# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ScholarPay.Shared/ScholarPay.Shared.csproj src/ScholarPay.Shared/
COPY src/ScholarPay.Payments.Worker/ScholarPay.Payments.Worker.csproj src/ScholarPay.Payments.Worker/

RUN dotnet restore src/ScholarPay.Payments.Worker/ScholarPay.Payments.Worker.csproj

COPY src/ScholarPay.Shared/ src/ScholarPay.Shared/
COPY src/ScholarPay.Payments.Worker/ src/ScholarPay.Payments.Worker/

RUN dotnet publish src/ScholarPay.Payments.Worker/ScholarPay.Payments.Worker.csproj \
	-c Release \
	--no-restore \
	-o /app/publish \
	/p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish ./

USER $APP_UID
ENTRYPOINT ["dotnet", "ScholarPay.Payments.Worker.dll"]
