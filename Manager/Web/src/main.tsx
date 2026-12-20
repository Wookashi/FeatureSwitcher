import React from 'react'
import ReactDOM from 'react-dom/client'
import App from './App'
import { installSessionRenewal } from './auth'
import './index.css'

installSessionRenewal()

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <App />
  </React.StrictMode>,
)
