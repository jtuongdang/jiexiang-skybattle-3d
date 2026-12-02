import { useState } from 'react';
import { StatsVersionsTab } from './StatsVersionsTab';
import { SurvivalSettingsPanel } from './SurvivalSettingsPanel';
import { SurvivalBotPanel } from './SurvivalBotPanel';
import { SurvivalEnergyPanel } from './SurvivalEnergyPanel';
import './aircraftManagement.css';

const sections = [
  { id: 'aircraft', name: 'Máy bay người chơi' },
  { id: 'drones', name: 'Drone Survival' },
  { id: 'bots', name: 'Phi công AI' },
  { id: 'energy', name: 'Lõi năng lượng' },
  { id: 'warships', name: 'Chiến hạm người chơi' },
  { id: 'convoys', name: 'Tàu hàng & Hộ tống' },
] as const;

export function AircraftManagementTab({ active }: { active: boolean }) {
  const [section, setSection] = useState<(typeof sections)[number]['id']>('aircraft');
  const showSimulation = section === 'aircraft' || section === 'warships' || section === 'convoys';

  return <div className="aircraft-management">
    <section className="card aircraft-management-header" aria-labelledby="aircraft-management-heading">
      <h2 id="aircraft-management-heading">Quản lý máy bay, drone và chiến hạm</h2>
      <div className="aircraft-management-sections" role="group" aria-label="Loại phương tiện">
        {sections.map(item => <button key={item.id} type="button"
          className={`btn${item.id === section ? ' btn-primary' : ''}`}
          aria-pressed={item.id === section}
          onClick={() => setSection(item.id)}>{item.name}</button>)}
      </div>
    </section>
    <div hidden={!showSimulation}>
      <StatsVersionsTab active={active && showSimulation} vehicle={showSimulation ? section : 'aircraft'} />
    </div>
    <div hidden={section !== 'drones'}>
      <SurvivalSettingsPanel section="drones" active={active && section === 'drones'} />
    </div>
    <div hidden={section !== 'bots'}>
      <SurvivalBotPanel active={active && section === 'bots'} />
    </div>
    <div hidden={section !== 'energy'}>
      <SurvivalEnergyPanel active={active && section === 'energy'} />
    </div>
  </div>;
}
