# CI-only image definitions: the shared "Estudiantes" runner only guarantees Docker + Compose,
# so SDK, runtimes and Python run inside these stages. Build from the repository root.

# --- .NET test suite -------------------------------------------------------------------------
# Projects target net9.0 while global.json requires SDK 10: add the .NET/ASP.NET Core 9 runtimes.
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime9

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS backend-test
# QuestPDF report tests need font discovery, same as the runtime image.
RUN apt-get update \
    && apt-get install -y --no-install-recommends fontconfig fonts-dejavu-core \
    && rm -rf /var/lib/apt/lists/*
COPY --from=runtime9 /usr/share/dotnet/shared/ /usr/share/dotnet/shared/
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY global.json ./
COPY ApiGestion/ApiGestion.csproj ApiGestion/
COPY DaoLibrary/DaoLibrary.csproj DaoLibrary/
COPY ServiceLibrary/ServiceLibrary.csproj ServiceLibrary/
COPY EntityLibrary/EntityLibrary.csproj EntityLibrary/
COPY ApiGestion.Tests/ApiGestion.Tests.csproj ApiGestion.Tests/
RUN dotnet restore ApiGestion.Tests/ApiGestion.Tests.csproj
COPY ApiGestion/ ApiGestion/
COPY DaoLibrary/ DaoLibrary/
COPY ServiceLibrary/ ServiceLibrary/
COPY EntityLibrary/ EntityLibrary/
COPY ApiGestion.Tests/ ApiGestion.Tests/
COPY database/migrations/ database/migrations/
COPY frontend-cacc/public/cacc-email-header.jpg frontend-cacc/public/
RUN dotnet build ApiGestion.Tests/ApiGestion.Tests.csproj -c Release --no-restore /p:UseAppHost=false
# SQL integration tests skip themselves: CACC_TEST_DB is never provided here.
# Record the exit code instead of failing the build, so results are exported either way.
RUN mkdir -p /results \
    && { dotnet test ApiGestion.Tests/ApiGestion.Tests.csproj -c Release --no-build --no-restore \
           --logger "trx;LogFileName=backend.trx" --results-directory /results; \
         echo $? > /results/exit-code; }

FROM python:3.14-slim AS backend-test-results
COPY --from=backend-test /results /results
COPY .ci/trx_to_junit.py /tools/trx_to_junit.py
RUN python /tools/trx_to_junit.py /results /results/backend.junit.xml \
    || echo 'TRX ausente o invalido' > /results/junit-error

# --- CI script tests (fake docker, no daemon needed) -----------------------------------------
FROM python:3.14-slim AS ci-scripts
WORKDIR /repo
COPY .ci/ .ci/
RUN for script in .ci/*.sh; do sh -n "$script"; done \
    && python -m unittest discover -s .ci/tests -p 'test_*.py' -v
