FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY AsciiBrowser.Web/AsciiBrowser.Web.csproj AsciiBrowser.Web/
RUN dotnet restore AsciiBrowser.Web/AsciiBrowser.Web.csproj
COPY AsciiBrowser.Web/ AsciiBrowser.Web/
RUN dotnet publish AsciiBrowser.Web/AsciiBrowser.Web.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
ENV PLAYWRIGHT_BROWSERS_PATH=/ms-playwright \
    ASPNETCORE_URLS=http://+:8080 \
    AsciiBrowser__DisableSandbox=true
# Downloads Chromium and its Linux system libraries into the image (needs network access during the build).
RUN dotnet AsciiBrowser.Web.dll --install-browsers --with-deps
EXPOSE 8080
ENTRYPOINT ["dotnet", "AsciiBrowser.Web.dll"]
