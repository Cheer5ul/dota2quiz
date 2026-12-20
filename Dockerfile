# Render (or any Docker host) image. Build: docker build -t dota-quiz-bot .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY DotaQuizBot.csproj .
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /app --no-restore
# Bake patch data and hero builds into the image: a sleeping free server then wakes without ~130 OpenDota calls.
RUN cd /app && (dotnet DotaQuizBot.dll --prefetch || echo "Prefetch failed: the server downloads data on start")

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# fontconfig lets SkiaSharp find system fonts; DejaVu Sans has Cyrillic for the cards.
RUN apt-get update \
 && apt-get install -y --no-install-recommends libfontconfig1 fonts-dejavu-core \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "DotaQuizBot.dll"]
