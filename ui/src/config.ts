//export const apiBaseUrl = window.location.origin; 
//export const apiBaseUrl = "http://localhost:8080";

export const apiBaseUrl = process.env.NODE_ENV === 'development'
  ? 'http://localhost:8080'
  : window.location.origin;

// The project page; also where releases (software updates) come from, see SoftwareUpdateService.Repository.
export const projectUrl = 'https://github.com/samartzidis/NanoBot';
