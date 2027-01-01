import logging
from datetime import datetime
from math import isfinite

import httpx

from app.core.config import Settings
from app.models.external_info import WeatherCurrent, WeatherCurrentResponse, WeatherLocation


logger = logging.getLogger(__name__)


class WeatherProviderError(RuntimeError):
    pass


class WeatherProvider:
    name = "open-meteo"

    def __init__(
        self,
        settings: Settings,
        *,
        transport: httpx.AsyncBaseTransport | None = None,
    ):
        self.settings = settings
        self._geocoding_client = httpx.AsyncClient(
            base_url=settings.open_meteo_geocoding_base_url,
            timeout=8.0,
            transport=transport,
        )
        self._forecast_client = httpx.AsyncClient(
            base_url=settings.open_meteo_forecast_base_url,
            timeout=8.0,
            transport=transport,
        )

    async def current_weather(self, location: str) -> WeatherCurrentResponse:
        query = location.strip()
        if not query or len(query) > 128 or not query.isprintable() or "://" in query:
            raise WeatherProviderError("Location is required.")

        try:
            place = await self._geocode(query)
            forecast = await self._current_forecast(place)
        except (ValueError, KeyError, TypeError, OverflowError):
            raise WeatherProviderError("Invalid weather response.") from None
        return WeatherCurrentResponse(
            provider=self.name,
            location=place,
            current=forecast,
        )

    async def _geocode(self, location: str) -> WeatherLocation:
        try:
            response = await self._geocoding_client.get(
                "/search",
                params={
                    "name": location,
                    "count": 1,
                    "language": "ja",
                    "format": "json",
                },
            )
            response.raise_for_status()
        except httpx.HTTPError as exc:
            logger.info("Open-Meteo geocoding failed: %s", type(exc).__name__)
            raise WeatherProviderError("Weather location lookup failed.") from exc

        payload = response.json()
        results = payload.get("results") if isinstance(payload, dict) else None
        if not isinstance(results, list) or not results or not isinstance(results[0], dict):
            raise WeatherProviderError("Location not found.")

        first = results[0]
        lat, lon = float(first["latitude"]), float(first["longitude"])
        if not (-90 <= lat <= 90 and -180 <= lon <= 180) or not str(first.get("name") or "").strip():
            raise WeatherProviderError("Invalid weather location.")
        return WeatherLocation(
            name=str(first["name"]),
            country=str(first.get("country") or ""),
            admin1=str(first.get("admin1") or ""),
            latitude=lat,
            longitude=lon,
            timezone=str(first.get("timezone") or ""),
        )

    async def _current_forecast(self, location: WeatherLocation) -> WeatherCurrent:
        try:
            response = await self._forecast_client.get(
                "/forecast",
                params={
                    "latitude": location.latitude,
                    "longitude": location.longitude,
                    "current": ",".join(
                        (
                            "temperature_2m",
                            "relative_humidity_2m",
                            "apparent_temperature",
                            "precipitation",
                            "weather_code",
                            "wind_speed_10m",
                        )
                    ),
                    "timezone": "auto",
                },
            )
            response.raise_for_status()
        except httpx.HTTPError as exc:
            logger.info("Open-Meteo forecast failed: %s", type(exc).__name__)
            raise WeatherProviderError("Weather forecast request failed.") from exc

        payload = response.json()
        current = payload.get("current", {}) if isinstance(payload, dict) else {}
        units = payload.get("current_units", {}) if isinstance(payload, dict) else {}
        if not isinstance(current, dict) or not isinstance(units, dict):
            raise WeatherProviderError("Invalid weather response.")
        # Do not pass off a daily forecast, an empty response or a date without
        # observation time as current conditions. Keep the provider's local time.
        timestamp = str(current.get("time") or "")
        if "T" not in timestamp:
            raise WeatherProviderError("Weather observation time is missing.")
        datetime.fromisoformat(timestamp)
        if not location.timezone:
            location.timezone = str(payload.get("timezone") or "")
        if not location.timezone:
            raise WeatherProviderError("Weather timezone is missing.")
        result = WeatherCurrent(
            time=timestamp,
            temperature=current.get("temperature_2m"),
            temperature_unit=str(units.get("temperature_2m") or ""),
            relative_humidity=current.get("relative_humidity_2m"),
            relative_humidity_unit=str(units.get("relative_humidity_2m") or ""),
            apparent_temperature=current.get("apparent_temperature"),
            apparent_temperature_unit=str(units.get("apparent_temperature") or ""),
            precipitation=current.get("precipitation"),
            precipitation_unit=str(units.get("precipitation") or ""),
            weather_code=current.get("weather_code"),
            wind_speed=current.get("wind_speed_10m"),
            wind_speed_unit=str(units.get("wind_speed_10m") or ""),
        )
        readings = (result.temperature, result.apparent_temperature, result.relative_humidity,
                    result.precipitation, result.wind_speed, result.weather_code)
        if not any(value is not None for value in readings) or any(
            value is not None and not isfinite(value) for value in readings
        ):
            raise WeatherProviderError("Current weather is unavailable.")
        return result
