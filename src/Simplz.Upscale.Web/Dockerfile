FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Simplz.Upscale.Web.csproj .
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg && rm -rf /var/lib/apt/lists/* \
    && mkdir /work && chown app /work
WORKDIR /app
COPY --from=build /app .
ENV WorkFolder=/work
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Simplz.Upscale.Web.dll"]
