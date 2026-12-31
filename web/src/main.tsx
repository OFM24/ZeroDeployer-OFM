import { QueryClientProvider } from '@tanstack/react-query';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { createHashRouter } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { Inicio } from './Inicio';
import { Marco } from './Marco';
import { PaginaApp } from './PaginaApp';
import { PaginaDespliegue } from './PaginaDespliegue';
import { cliente } from './consultas';
import './estilos.css';

const rutas = createHashRouter([
  {
    element: <Marco />,
    children: [
      { path: '/app/:nombre', element: <PaginaApp /> },
      { path: '/despliegue/:id', element: <PaginaDespliegue /> },
      { path: '*', element: <Inicio /> }
    ]
  }
]);

createRoot(document.getElementById('app')!).render(
  <StrictMode>
    <QueryClientProvider client={cliente}>
      <RouterProvider router={rutas} />
    </QueryClientProvider>
  </StrictMode>
);
