FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Simplz.Upscale.Web.csproj .
RUN dotnet restore --use-current-runtime
COPY . .
RUN dotnet publish -c Release -o /app --no-restore --use-current-runtime --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:11.0
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg && rm -rf /var/lib/apt/lists/* \
    && mkdir /work && chown app /work
WORKDIR /app
COPY --from=build /app .
# Finds number plates. From https://github.com/ankandrew/open-image-models (MIT licence).
ADD --chmod=644 --checksum=sha256:2b878b38d9aa07b6ddc3ea75c4ffcb39869bc5c218e0a14002f60ab2f7b0be9a \
    https://github.com/ankandrew/open-image-models/releases/download/assets/yolo-v9-s-608-license-plates-end2end.onnx /app/plates.onnx
ENV WorkFolder=/work PlateModel=/app/plates.onnx
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Simplz.Upscale.Web.dll"]
