// PENDIENTE ANTES DE DESPLEGAR: reemplazar por la URL pública real de la API (terminada en /api).
// Con el valor de ejemplo, el frontend publicado no puede hablar con ninguna API.
// La API, a su vez, tiene que permitir este origen en Cors:AllowedOrigins (por ejemplo, el dominio de Vercel).
export const environment = {
  production: true,
  apiUrl: 'https://TU_PROYECTO.up.railway.app/api',
  // PENDIENTE ANTES DE DESPLEGAR: la URL pública real de la puerta de entrada del Portal Deportivo (el gateway, no la API ni el sitio de ellos).
  deportivoUrl: 'https://TU_PORTAL_DEPORTIVO.example.com',
};
