FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG LauncherProductProps
WORKDIR /src

COPY . ./
RUN if [ -n "${LauncherProductProps}" ]; then \
        case "${LauncherProductProps}" in \
            /*) resolved="${LauncherProductProps}" ;; \
            *) resolved="${PWD}/${LauncherProductProps}" ;; \
        esac; \
        dotnet publish kit/src/LauncherKit.FeedEditor/LauncherKit.FeedEditor.csproj \
            --configuration Release --output /app/publish /p:UseAppHost=false \
            "-p:LauncherProductProps=${resolved}"; \
    else \
        dotnet publish kit/src/LauncherKit.FeedEditor/LauncherKit.FeedEditor.csproj \
            --configuration Release --output /app/publish /p:UseAppHost=false; \
    fi

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish ./
USER $APP_UID
ENTRYPOINT ["dotnet", "LauncherKit.FeedEditor.dll"]
