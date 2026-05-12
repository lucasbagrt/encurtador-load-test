FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY EncurtadorApi.csproj .
RUN dotnet restore
COPY . .
RUN dotnet publish EncurtadorApi.csproj \
        -c Release \
        -p:PublishReadyToRun=true \
        -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://0.0.0.0:8080 \
    DOTNET_gcServer=1 \
    DOTNET_GCConcurrent=1 \
    DOTNET_TieredCompilation=1 \
    DOTNET_TC_QuickJitForLoops=1
EXPOSE 8080
ENTRYPOINT ["dotnet", "EncurtadorApi.dll"]
