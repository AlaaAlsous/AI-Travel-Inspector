# AI Travel Inspector

![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)
![Tesseract OCR](https://img.shields.io/badge/OCR-Tesseract-5A5A5A)
![Groq](https://img.shields.io/badge/AI-Groq-F55036)
![Docker](https://img.shields.io/badge/Docker-2496ED)
![HTML5](https://img.shields.io/badge/HTML5-E34F26)
![CSS3](https://img.shields.io/badge/CSS3-1572B6)
![JavaScript](https://img.shields.io/badge/JavaScript-F7DF1E)

AI Travel Inspector hjälper dig att samla resebokningar på ett ställe. Ladda upp
flyg, hotell och aktivitetsdokument så läser appen av innehållet och en
AI-modell skapar en strukturerad resplan. Du kan sedan ställa frågor om resan i en
inbyggd chatt.

## Funktioner

- Läser PDF-, PNG-, JPG-, JPEG-, TIFF- och BMP-filer med OCR.
- Skapar en resplan med resenärer, datum, sammanfattning och bokningsdelar.
- Visar resan som en kronologisk tidslinje.
- Sparar, öppnar, redigerar och tar bort resor.
- Låter dig chatta om resan och rensa chatthistoriken.
- Har konton med inloggning, där varje användare bara ser sina egna resor.
- Kan installeras som app på mobil och dator.
- Fungerar på mobil och har ljust och mörkt tema. Temat följer systemet tills du
  väljer själv med knappen.

Varje uppladdad fil får vara högst **20 MB**. Filer där OCR inte hittar läsbar
text kan inte användas.

## Förutsättningar

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- En API-nyckel till en AI-tjänst med OpenAI-kompatibelt API, till exempel
  [Groq](https://console.groq.com/keys) som har en gratisnivå
- För att läsa dokument, ett av följande:
  - Docker (Poppler och Tesseract ingår i imagen)
  - Poppler och Tesseract installerade lokalt
  - En Azure AI Document Intelligence-resurs

## Kom igång

Öppna PowerShell i projektets rotmapp och gå till appmappen:

```powershell
cd AI_Travel_Inspector
Copy-Item .env.example .env
```

Öppna `AI_Travel_Inspector\.env` och fyll i din nyckel:

```dotenv
OPENAI_ENDPOINT=https://api.groq.com/openai/v1
OPENAI_KEY=<din-nyckel>
OPENAI_DEPLOYMENT=openai/gpt-oss-120b
OPENAI_MAX_INPUT_CHARS=12000
```

`OPENAI_MAX_INPUT_CHARS` är valfri och begränsar hur mycket dokumenttext som
skickas per anrop, eftersom gratisnivåer har låga gränser. Vill du använda Azure
AI Document Intelligence fyller du även i `DOCUMENT_ENDPOINT` och `DOCUMENT_KEY`.

Fyra valfria inställningar begränsar användningen. Är de tomma gäller värdena här:

| Inställning | Standard | Gräns |
| --- | --- | --- |
| `AI_DAILY_LIMIT_PER_USER` | 10 | AI-anrop per användare och dygn |
| `AI_DAILY_LIMIT_TOTAL` | 45 | AI-anrop per dygn för hela appen |
| `STORAGE_LIMIT_MB_PER_USER` | 50 | Sparad data per användare i MB |
| `STORAGE_LIMIT_MB_TOTAL` | 5120 | Sparade resor för alla användare i MB (5 GB) |

Starta appen från `AI_Travel_Inspector`:

```powershell
dotnet run
```

Öppna sedan **http://localhost:5136** i webbläsaren.

> `.env` är git-ignorerad. Lägg aldrig riktiga nycklar i källkod eller i Git.

## Använd appen

1. Välj eller dra in en eller flera bokningsfiler.
2. Tryck **Extract Travel Information** för att läsa dokumenten.
3. Granska dokumentlistan och välj **Generate Travel Summary**.
4. Öppna den skapade resan under **Saved Trips**. Där kan du redigera resans
   dokument, ta bort resan eller fråga chatten om resan.

Modellen skapar bland annat segment av typen Flight, Hotel, Activity och
Transport. Kontrollera alltid datum, tider, resenärsnamn och bokningsreferenser
mot originaldokumenten innan du förlitar dig på resplanen.

## Så fungerar det

1. `LocalDocumentAnalysisService` läser texten med Poppler, och med Tesseract när
   filen är en bild eller en skannad PDF. Om `DOCUMENT_ENDPOINT` är ifylld
   används i stället `DocumentAnalysisService` med Azure.
2. `GenerativeAiService` skickar dokumenttexten till AI-tjänsten via Chat
   Completions API och använder Structured Outputs för att få ett svar i resplanens JSON-
   format.
3. Backend-koden mappar svaret till modellerna `TravelPlan`, `TripSegment`,
   `TravelDocument` och `ChatTurn`.
4. `JsonTravelRepository` sparar resorna lokalt i
   `AI_Travel_Inspector\Data\trips`, med en fil per användare.
5. Den statiska frontendkoden i `wwwroot` visar resan och kommunicerar med
   backendens API.

Structured Outputs hjälper modellen att följa rätt format, men garanterar inte
att uppgifterna är korrekta. Långa dokumenttexter kan dessutom kortas innan de
skickas till modellen.

## Konfiguration och utveckling

Viktiga filer och mappar:

```text
AI_Travel_Inspector/
├── Models/        Resemodeller
├── Repositories/  JSON-baserad lagring
├── Services/      OCR- och AI-integration
├── wwwroot/       HTML, CSS och JavaScript
├── Data/          Lokalt sparade konton och resor
├── .env.example   Mall för lokal konfiguration
└── Program.cs     API-endpoints och appstart
AI_Travel_Inspector.Tests/  Tester för gränserna
```

Bygg projektet från appmappen:

```powershell
dotnet build
```

Kör testerna från projektets rotmapp. De använder en låtsas-AI och en egen
tillfällig datamapp:

```powershell
cd AI_Travel_Inspector.Tests
dotnet test
```

API:t har bland annat följande endpoints:

| Metod | Endpoint | Beskrivning |
| --- | --- | --- |
| `GET` | `/api/auth/me` | Visa inloggad användare |
| `POST` | `/api/auth/register` | Skapa konto |
| `POST` | `/api/auth/login` | Logga in |
| `POST` | `/api/auth/logout` | Logga ut |
| `POST` | `/api/analyze` | OCR på en uppladdad fil |
| `GET` | `/api/travel` | Lista sparade resor |
| `POST` | `/api/travel` | Skapa en resa från extraherade dokument |
| `GET` | `/api/travel/{id}` | Hämta en resa |
| `PUT` | `/api/travel/{id}` | Bygg om en resa från dokumenten |
| `POST` | `/api/travel/{id}/chat` | Skicka ett chattmeddelande |
| `DELETE` | `/api/travel/{id}` | Ta bort en resa |
| `DELETE` | `/api/travel/{id}/chat` | Rensa en resas chatthistorik |

## Docker

```powershell
docker build -t ai-travel-inspector .
docker run --rm -p 8080:8080 --env-file AI_Travel_Inspector/.env -v travel-data:/app/Data ai-travel-inspector
```

Appen lyssnar på port **8080**.

- `REGISTRATION_CODE` läggs till i `.env` om det ska krävas en inbjudningskod för
  att skapa konto.
- Volymen `/app/Data` behövs, annars försvinner konton och resor när containern
  byts ut.
- Öppna appen via **https**. Inloggningen fungerar inte över vanlig http, förutom
  på `localhost`.

### Styra appen från App Admin

Med `ADMIN_API_KEY` (minst 32 tecken) startar en admin-del på port **8090**. Där kan
App Admin läsa status, ändra gränser, pausa AI, öppna eller stänga för nya konton
och skapa inbjudningskoder som fungerar en gång i 7 dagar. Där går det också att se och
ta bort konton.

- Porten ska bara nås inom serverns interna nätverk. Lägg den aldrig under **Ports
  Exposes** eller **Port Mappings** i Coolify.
- Tills en inställning ändras från App Admin gäller miljövariablerna. Därefter
  gäller de sparade värdena i `Data\app-settings.json`, även efter en omstart.
- `REGISTRATION_CODE` fungerar bredvid engångskoderna så länge kod krävs.
- Kontolistan visar användarnamn, när kontot skapades och hur mycket det sparar.
  Lösenord, resor, dokument och chattar visas aldrig.
- Ett borttaget konto försvinner med sina resor och sin AI-räknare, och personen
  loggas ut direkt på alla enheter. Det går inte att ångra i appen.

## Data och säkerhet

- Dokument läses på den egna servern, om inte Azure har konfigurerats.
- Den extraherade texten skickas till AI-tjänsten för att skapa resplanen och
  besvara chattfrågor.
- Resor, dokumenttext och chatthistorik sparas lokalt i `Data\trips`,
  med en fil per användare. En äldre `travel.json` delas upp automatiskt och
  sparas som `travel-old-<tid>.json`.
- Chatthistoriken är begränsad till de senaste 40 meddelandena per resa.
- Lösenord sparas bara som hash i `Data\users.json`. Inloggningen ligger i en
  HttpOnly-cookie som gäller i 14 dagar.
- Inloggning och registrering är begränsade till 20 försök per 15 minuter och
  IP-adress.
- `REGISTRATION_CODE` är en inbjudningskod som krävs för att skapa konto. Är den
  tom kan vem som helst registrera sig.
- Engångskoder sparas bara som hash i `Data\invites.json`.
- Är `Data\app-settings.json` skadad stängs nya konton tills inställningarna sparas
  igen. Resten av appen fungerar.
- Varje anrop till AI-tjänsten räknas i `Data\ai-usage.json`: när en resa skapas
  eller byggs om och för varje chattfråga. Räkningen börjar om 00:00 UTC. När
  gränsen är nådd fungerar resten av appen som vanligt.
- Sparade resor, med dokumenttext och chatt, får som standard ta högst 50 MB per användare
  och 5 GB för alla tillsammans.
- Glömda lösenord kan inte återställas i appen.

## Teknik

- ASP.NET Core Minimal APIs på .NET 10
- Poppler och Tesseract, eller Azure AI Document Intelligence
- OpenAI-kompatibelt Chat Completions API, till exempel Groq
- Docker
- HTML, CSS och vanlig JavaScript

## Utvecklare
**Alaa Alsous**