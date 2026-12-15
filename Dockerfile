# Imagen para Azure Container Apps o App Service (contenedor).
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY global.json ./
COPY src/PfTodoMcp/PfTodoMcp.csproj src/PfTodoMcp/
RUN dotnet restore src/PfTodoMcp/PfTodoMcp.csproj
COPY src/ src/
RUN dotnet publish src/PfTodoMcp/PfTodoMcp.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "PfTodoMcp.dll"]
